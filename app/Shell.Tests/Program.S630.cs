extern alias leafcore;

using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Explorer;
using DuplexScanPDF.Shell.UI.Projects;
using DuplexScanPDF.Shell.UI.Search;
using leafcore::Leaf.Workspace;
using SN = DuplexScanPDF.Shell.UI.Search.SearchPanel.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.30 T466-T471 (spec _handoff/S6_30_SEARCH_RECENT_SPEC_zh_TW.md, G1-G7 A): one search for everything and one
/// 最近.</summary>
internal static partial class Program
{
    /// <summary>Test folders only: none of this computer's own folders stays pinned, so none is looked in.</summary>
    private static void S630Only(ShellViewModel vm, string? notes, params string[] pins)
    {
        foreach (string p in vm.Quick.Pinned) vm.Quick.Unpin(p);
        foreach (string p in pins) vm.Quick.Pin(p);
        if (notes is not null) vm.Services.Notes.SaveRoots([notes]);
        vm.Search.Delay = TimeSpan.Zero;
    }

    private static void S630Find(ShellViewModel vm, string query)
    {
        if (!vm.Search.IsOpen) vm.Search.Open();
        vm.Search.SetQuery(query);
        Pump(() => vm.Search.Done, 60);
        True(vm.Search.Done, "searched: " + query);
    }

    private static string S630Titles(ShellViewModel vm, FoundGroup group) =>
        string.Join(",", vm.Search.Found[group].Items.Select(i => i.Title).Order(StringComparer.Ordinal));

    private static string S630Sorted(params string[] titles) => string.Join(",", titles.Order(StringComparer.Ordinal));

    /// <summary>A project 論文訪談 with a folder, a source and two notes, and an archived one with the same things.</summary>
    private static Guid S630Seed(string leaf, string files)
    {
        using var s = WorkspaceService.Open(leaf, NewDir("s630-temp")).Value;
        var ws = s.CreateWorkspace("群組").Value;
        var p = s.CreateProject(ws.Id, null, "論文訪談").Value;
        var root = s.AddFolder(p.Id, files).Value;
        True(s.RegisterSource(p.Id, root.Id, "訪談錄音.txt").Ok, "a source");
        True(s.Notes.Create(p.Id, "整理", [NoteEditing.Paragraph(null, "第一次 訪談 的 Summary 重點")]).Ok, "a note");
        True(s.Notes.Create(p.Id, "其他", [NoteEditing.Paragraph(null, "沒有關係")]).Ok, "another note");
        string gone = NewDir("s630-old");
        S621Write(Path.Combine(gone, "訪談舊檔.txt"));
        var q = s.CreateProject(ws.Id, null, "舊訪談").Value;
        True(s.RegisterSource(q.Id, s.AddFolder(q.Id, gone).Value.Id, "訪談舊檔.txt").Ok && s.Notes.Create(q.Id, "舊訪談筆記").Ok, "the same in another");
        S630Archive(s, q.Id.Value);
        return p.Id.Value;
    }

    private static void S630Archive(WorkspaceService s, Guid project)
    {
        var now = s.Tree().Value.SelectMany(w => w.Projects).Single(x => x.Project.Id.Value == project).Project;
        True(s.Archive(now.Id, now.Revision).Ok, "archived");
    }

    /// <summary>T466 (G2, G3, G6 A): the four groups; every word must be there; one character looks in names only; archived
    /// things are left out; no database is made and no worker started; a database that cannot be read leaves the other
    /// groups; what was typed is not written anywhere.</summary>
    private static void T466SearchGroups()
    {
        string leaf = NewDir("s630-leaf"), files = NewDir("s630-files"), root = NewDir("s630-notes");
        Directory.Delete(leaf);
        S621Write(Path.Combine(files, "訪談錄音.txt"));
        SaveNote(root, "週會", "跟訪談有關的 summary");
        SaveNote(root, "訪談草稿", "x");
        int workers = 0;
        var (window, vm, _) = OpenS69(leaf, worker: _ => { workers++; return null; });
        S630Only(vm, root, files, root);
        (string, string, string, string) Groups() => (S630Titles(vm, FoundGroup.Projects), S630Titles(vm, FoundGroup.Notes), S630Titles(vm, FoundGroup.Content), S630Titles(vm, FoundGroup.Files));
        try
        {
            S630Find(vm, "訪談");
            Eq(("", S630Sorted("訪談草稿", "週會"), "", "訪談錄音.txt"), Groups(), "no database: handwritten notes and files; a note's file is not listed twice");
            True(!Directory.Exists(leaf) && vm.Search.Found.Values.All(f => !f.Failed), "none is made, nothing to say");

            S630Seed(leaf, files);
            S630Find(vm, "訪談 ");
            Eq(("論文訪談", S630Sorted("整理", "訪談草稿", "週會"), "訪談錄音.txt", "訪談錄音.txt"), Groups(), "the four groups, without the archived project's");
            var typed = vm.Search.Found[FoundGroup.Notes].Items.Single(i => i.Title == "整理");
            True(typed is { Kind: FoundKind.Document, Place: "論文訪談" } && typed.Snippet.Contains("訪談", StringComparison.Ordinal), "where it is and the words around it");
            S630Find(vm, "SUMMARY 訪談");
            Eq((S630Sorted("整理", "週會"), ""), (S630Titles(vm, FoundGroup.Notes), S630Titles(vm, FoundGroup.Files)), "both words, any case");
            S630Find(vm, "訪");
            Eq(("論文訪談", "訪談草稿", "訪談錄音.txt"), (S630Titles(vm, FoundGroup.Projects), S630Titles(vm, FoundGroup.Notes), S630Titles(vm, FoundGroup.Files)), "one character: names only");
            foreach (string odd in new[] { "\"訪談", "---", "%_*", "沒有這個東西" })
            {
                S630Find(vm, odd);
                True(vm.Search.Found.Values.All(f => !f.Failed), "no failure for " + odd);
            }
            True(vm.Search.Found.Values.All(f => f.Items.Count == 0), "nothing found");
            Eq((0, true), (workers, vm.Projects is null), "no worker, and the 專案 page was not made");
            vm.Search.SetQuery("訪談");
            vm.Search.SetQuery("沒有關");
            S630Find(vm, "沒有關係");
            Eq(("其他", ""), (S630Titles(vm, FoundGroup.Notes), S630Titles(vm, FoundGroup.Files)), "typed on while it was searching: the last words count");
            foreach (string folder in new[] { vm.ExplorerData, vm.Services.Settings.DataDirectory, vm.Services.Notes.DataDirectory }.Where(Directory.Exists))
                foreach (string f in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
                    True(!File.ReadAllText(f, Encoding.UTF8).Contains("沒有關", StringComparison.Ordinal), "not written to " + f);
        }
        finally { Close(window, vm); }

        string bad = NewDir("s630-bad"), db = Path.Combine(bad, "catalog", "leaf.sqlite");
        S621Write(db, "this is not a database, and it stays as it is");
        string sha = Sha(db);
        (window, vm, var view) = OpenS69(bad);
        S630Only(vm, root, files);
        try
        {
            S630Find(vm, "訪談");
            Eq((true, true, true, false), (vm.Search.Found[FoundGroup.Projects].Failed, vm.Search.Found[FoundGroup.Notes].Failed, vm.Search.Found[FoundGroup.Content].Failed, vm.Search.Found[FoundGroup.Files].Failed), "what cannot be read");
            Eq((S630Sorted("訪談草稿", "週會"), "訪談錄音.txt", sha), (S630Titles(vm, FoundGroup.Notes), S630Titles(vm, FoundGroup.Files), Sha(db)), "the rest is there, the file as it was");
            Pump(() => S621Has(view, SN.SayPrefix + FoundGroup.Projects));
            Eq("有一部分現在讀不到。", Named<TextBlock>(view, SN.SayPrefix + FoundGroup.Projects).Text, "and it says so");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T467 (G2, G3 A): file names under the pinned folders, with 最近; hidden and system folders, links and network
    /// places are not looked in; the limits stop it and say so; many files never hold up the window.</summary>
    private static void T467SearchFiles()
    {
        string leaf = NewDir("s630-leaf"), files = NewDir("s630-files"), away = NewDir("s630-away");
        Directory.Delete(leaf);
        S621Write(Path.Combine(files, "a", "b", "目標 1.txt"));
        S621Write(Path.Combine(files, "目標資料夾", "別的.txt"));
        S621Write(Path.Combine(files, "hidden", "目標 2.txt"));
        File.SetAttributes(Path.Combine(files, "hidden"), FileAttributes.Directory | FileAttributes.Hidden);
        S621Write(Path.Combine(files, "system", "目標 3.txt"));
        File.SetAttributes(Path.Combine(files, "system"), FileAttributes.Directory | FileAttributes.System);
        S621Write(Path.Combine(files, "目標 4.txt"));
        File.SetAttributes(Path.Combine(files, "目標 4.txt"), FileAttributes.Hidden);
        S621Write(Path.Combine(away, "目標 5.txt"));
        Junction258(away, Path.Combine(files, "link"));
        string recent = Path.Combine(NewDir("s630-recent"), "目標 6.txt");
        S621Write(recent);
        var (window, vm, _) = OpenS69(leaf);
        S630Only(vm, null, files, Path.Combine(files, "a"), Path.Combine(files, "link"), @"\\localhost\none");
        try
        {
            vm.Quick.NoteFile(recent);
            vm.Quick.NoteFile(Path.Combine(away, "目標 7.txt"));
            Eq(files, string.Join("|", vm.Search.Search.Folders()), "each folder once, no link and no network place");
            S630Find(vm, "目標");
            Eq("目標 1.txt,目標 6.txt", S630Titles(vm, FoundGroup.Files), "names only, of files that are there and may be seen");
            True(!vm.Search.Found[FoundGroup.Files].Partial, "all of it");

            for (int i = 0; i < 6000; i++)
            {
                string dir = Path.Combine(files, "many", (i / 500).ToString(System.Globalization.CultureInfo.InvariantCulture));
                if (i % 500 == 0) Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, $"大量 {i:0000}.txt"), "");
            }
            S630Find(vm, "5999");
            Eq("大量 5999.txt", S630Titles(vm, FoundGroup.Files), "found among thousands");
            S630Find(vm, "大量");
            True(vm.Search.Found[FoundGroup.Files] is { Partial: true, Items.Count: GlobalSearch.MaxHits }, "too many: the first ones, and it says so");
            vm.Search.Search.MaxFiles = 100;
            S630Find(vm, "5999 ");
            True(vm.Search.Found[FoundGroup.Files] is { Partial: true, Items.Count: 0 }, "stopped at the number of files");
            vm.Search.Search.MaxFiles = 100_000;
            vm.Search.Search.MaxTime = TimeSpan.Zero;
            S630Find(vm, "5998");
            True(vm.Search.Found[FoundGroup.Files].Partial, "stopped at the time");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T468 (G1, G3, G4 A): the panel opens from the workspace row, the home page and Ctrl+K on every page, and closes
    /// with Esc or a click outside; arrows and Enter choose; 顯示更多; the words are kept; nothing typed shows 最近.</summary>
    private static void T468SearchPanel()
    {
        string leaf = NewDir("s630-leaf"), files = NewDir("s630-files");
        for (int i = 0; i < 30; i++) S621Write(Path.Combine(files, $"報告 {i:00}.txt"));
        var (window, vm, view) = OpenS69(leaf);
        S630Only(vm, null, files);
        try
        {
            bool Shown() => S621Has(view, SN.Panel);
            True(!Shown() && vm.Bar.Count == 10, "closed at first, the bar as before");
            S621Click(view, SN.HomeOpen);
            Pump(() => Shown() && Named<TextBox>(view, SN.Box).IsFocused);
            var box = Named<TextBox>(view, SN.Box);
            True(box.IsFocused, "the cursor is in the box");
            S621Key(box, Avalonia.Input.Key.Escape);
            True(!Shown(), "Esc closes it");
            foreach (var n in vm.Nav)
            {
                vm.Navigate(n.Key);
                Pump(() => true);
                S621Key(view.CurrentPage!, Avalonia.Input.Key.K, KeyModifiers.Control);
                True(Shown(), "Ctrl+K on " + n.Key);
                S621Key(view.CurrentPage!, Avalonia.Input.Key.K, KeyModifiers.Control);
                True(Shown(), "again: it stays");
                S621Key(Named<TextBox>(view, SN.Box), Avalonia.Input.Key.Escape);
            }
            vm.Quick.ClearHistory();
            vm.Navigate(ShellViewModel.HistoryKey);
            Pump(() => true);
            S621Click(view, SN.Open);
            Pump(() => Shown() && S621Has(view, SN.Nothing));
            Eq("還沒有最近打開的東西。", Named<TextBlock>(view, SN.Nothing).Text, "nothing opened yet");

            Named<TextBox>(view, SN.Box).Text = "報告";
            Pump(() => vm.Search.Query == "報告" && vm.Search.Done && S621Has(view, SN.RowPrefix + 4), 30);
            int Rows() => view.GetVisualDescendants().OfType<Button>().Count(b => b.Name?.StartsWith(SN.RowPrefix, StringComparison.Ordinal) == true);
            Eq(5, Rows(), "five at first");
            S621Click(view, SN.MorePrefix + FoundGroup.Files);
            Eq(25, Rows(), "顯示更多");
            S621Click(view, SN.MorePrefix + FoundGroup.Files);
            Eq((30, false), (Rows(), S621Has(view, SN.MorePrefix + FoundGroup.Files)), "all of them");
            box = Named<TextBox>(view, SN.Box);
            True(box.IsFocused, "the cursor is in the box again");
            S621Key(box, Avalonia.Input.Key.Up);
            Eq(0, vm.Search.Selected, "not above the first");
            for (int i = 0; i < 12; i++) S621Key(box, Avalonia.Input.Key.Down);
            Pump(() => true);
            var row = Named<Button>(view, SN.RowPrefix + 12);
            var scroll = Named<ScrollViewer>(view, SN.Scroll);
            var at = BoxIn(row, scroll);
            True(vm.Search.Selected == 12 && row.Classes.Contains("chosen") && at.Y >= 0 && at.Bottom <= scroll.Bounds.Height + 1, "chosen, and scrolled to: " + at);
            string title = vm.Search.Choices[12].Title;
            S621Key(box, Avalonia.Input.Key.Enter);
            Pump(() => vm.CurrentKey == ShellViewModel.ExplorerKey && vm.Explorer is { Loading: false, Selected.Count: 1 }, 30);
            Eq((false, title, files), (Shown(), vm.Explorer!.Selected[0].Name, vm.Explorer.Folder), "Enter goes to the file in its folder");
            S621Key(view.CurrentPage!, Avalonia.Input.Key.K, KeyModifiers.Control);
            Pump(() => vm.Search.Done);
            Eq(("報告", 30), (Named<TextBox>(view, SN.Box).Text, vm.Search.Found[FoundGroup.Files].Items.Count), "the words and what was found are still there");
            Named<TextBox>(view, SN.Box).Text = "沒有的東西";
            Pump(() => vm.Search.Query == "沒有的東西" && vm.Search.Done && S621Has(view, SN.Nothing), 30);
            Eq("找不到。", Named<TextBlock>(view, SN.Nothing).Text, "nothing found");
            var outside = new Point(6, view.Bounds.Height - 6);
            window.MouseDown(outside, MouseButton.Left);
            window.MouseUp(outside, MouseButton.Left);
            Pump(() => !Shown());
            True(!Shown(), "a click outside closes it");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T469 (G4 A): each kind opens where it is, and no file is run; a 文件筆記, a handwritten note or a text edit that
    /// is not saved stays; 交給筆記 does not close such a note either.</summary>
    private static void T469OpenFound()
    {
        string leaf = NewDir("s630-leaf"), files = NewDir("s630-files"), root = NewDir("s630-notes");
        S621Write(Path.Combine(files, "訪談錄音.txt"));
        S621Write(Path.Combine(files, "訪談.exe"));
        SaveNote(root, "訪談手寫", "x");
        SaveNote(root, "訪談第二", "x");
        S630Seed(leaf, files);
        var ran = new List<string>();
        var (window, vm, view) = OpenS69(leaf, ran.Add);
        S630Only(vm, root);
        try
        {
            void Open(FoundKind kind, string title)
            {
                S630Find(vm, vm.Search.Query == "訪談" ? "訪談 " : "訪談");
                vm.Search.Choose(vm.Search.Found.Values.SelectMany(f => f.Items).Single(i => i.Kind == kind && i.Title == title));
                Pump(() => true);
            }
            Open(FoundKind.File, "訪談.exe");
            Pump(() => vm.Explorer is { Loading: false, Selected.Count: 1 }, 30);
            Eq((ShellViewModel.ExplorerKey, "訪談.exe", 0), (vm.CurrentKey, vm.Explorer!.Selected[0].Name, ran.Count), "a program is selected, not run");
            vm.Explorer.SetFilter(ExplorerFilter.Pdf);
            vm.Explorer.SetSearch("別的");
            Open(FoundKind.File, "訪談錄音.txt");
            Pump(() => vm.Explorer is { Loading: false, Selected.Count: 1 } e && e.Selected[0].Name == "訪談錄音.txt", 30);
            Eq("訪談錄音.txt", vm.Explorer.Selected.Single().Name, "no filter left over hides it");

            Open(FoundKind.Project, "論文訪談");
            Pump(() => vm.Projects is { Busy: false, Project: not null }, 30);
            var page = (ProjectsPage)view.CurrentPage!;
            S628Settle(page);
            var pvm = vm.Projects!;
            Eq(("論文訪談", 0), (pvm.Project!.Name, pvm.Tab), "the project");
            Open(FoundKind.Source, "訪談錄音.txt");
            Pump(() => pvm is { Busy: false, Tab: 1 });
            Eq(1, pvm.Tab, "the source, from the page that is open already");
            Open(FoundKind.Document, "整理");
            Pump(() => pvm is { Busy: false, OpenNote: not null });
            Eq("整理", pvm.OpenNote!.Title, "the 文件筆記");
            pvm.AddBlock(0, "paragraph");
            Open(FoundKind.Document, "整理");
            S628Settle(page);
            True(pvm.NoteDirty && pvm.Ask == NoteAsk.None, "the same one: the change is there");
            vm.Navigate(ShellViewModel.Home);
            Open(FoundKind.Project, "論文訪談");
            S628Settle(page);
            True(pvm.NoteDirty && pvm.OpenNote?.Title == "整理", "the change that is not saved stays");

            Open(FoundKind.Handwritten, "訪談手寫");
            Pump(() => vm.Notes?.Detail is { Loading: false }, 30);
            var notes = vm.Notes!;
            Eq((ShellViewModel.NotesKey, "訪談手寫", true), (vm.CurrentKey, notes.Detail!.Entry.Title, pvm.NoteDirty), "the handwritten note");
            var edit = notes.Detail.BeginEditAsync();
            Pump(() => edit.IsCompleted);
            notes.Detail.EditTitle = "改了";
            Open(FoundKind.Handwritten, "訪談第二");
            Pump(() => view.ToastText is not null);
            Eq(("改了", vm.T("search.held")), (notes.Detail!.EditTitle, view.ToastText), "a text edit that is not saved stays, and it says so");
            notes.Detail.CancelEditCommand.Execute(null);
            notes.Detail.OpenInk(0);
            var ink = notes.Detail.InkEditor!;
            Pump(() => ink.AddPageCommand.CanExecute(null), 30);
            ink.AddPageCommand.Execute(null);
            Pump(() => ink.HasUnsaved);
            True(ink.HasUnsaved, "a change in the handwriting editor");
            Open(FoundKind.Handwritten, "訪談第二");
            Pump(() => ink.AskingToLeave);
            True(ink.AskingToLeave && ink.HasUnsaved && ReferenceEquals(notes.Detail?.InkEditor, ink), "handwriting that is not saved asks first");
            vm.GiveToNotes(Path.Combine(files, "訪談錄音.txt"));
            True(ReferenceEquals(notes.Detail?.InkEditor, ink) && ink.HasUnsaved && notes.Import is null, "交給筆記 does not close it either");
            ink.LeaveDiscardCommand.Execute(null);
            Pump(() => notes.Detail is { InkEditor: null });
            Open(FoundKind.Handwritten, "訪談第二");
            Pump(() => notes.Detail?.Entry.Title == "訪談第二", 30);
            Eq(("訪談第二", 0), (notes.Detail!.Entry.Title, ran.Count), "then it opens; nothing was run");

            notes.CloseDetailCommand.Execute(null);
            SaveNote(root, "訪談新的", "x");
            string made = Path.Combine(root, "訪談新的.tnote");
            vm.OpenFound(new FoundItem(FoundKind.Handwritten, "訪談新的", "", Path: made));
            Pump(() => notes.Detail?.Entry.Title == "訪談新的", 30);
            Eq("訪談新的", notes.Detail?.Entry.Title, "a note made since the page was read");
            notes.CloseDetailCommand.Execute(null);
            string other = Path.Combine(files, "別處.tnote");
            File.Copy(made, other);
            vm.OpenFound(new FoundItem(FoundKind.Handwritten, "別處", "", Path: other));
            Pump(() => vm.CurrentKey == ShellViewModel.ExplorerKey && vm.Explorer is { Loading: false, Selected.Count: 1 } e && e.Selected[0].Name == "別處.tnote", 30);
            Eq("別處.tnote", vm.Explorer.Selected.Single().Name, "a note outside the notes folders is shown in its folder");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T470 (G5, G6 A): one record for the home page, the files view and the panel: files, notes and projects; only
    /// ids and times are written for a 文件筆記 and a project; archived and missing ones are not shown; both switches and
    /// 清除全部紀錄 work; a record of the older version is read.</summary>
    private static void T470OneRecent()
    {
        string folder = NewDir("s630-quick");
        S621Write(Path.Combine(folder, "quick.json"), "{\"version\":1,\"record\":true,\"pinned\":[],\"frequent\":[],\"recent\":[{\"path\":\"C:/a.pdf\",\"count\":1,\"last\":\"2026-12-01T00:00:00Z\"}]}");
        var q = new QuickAccessStore(folder, []);
        Eq((1, 0), (q.Recent.Count, q.RecentItems.Count), "the older version's record");
        for (int i = 0; i < 25; i++) q.NoteItem("project", Guid.NewGuid(), Guid.NewGuid());
        var again = q.RecentItems[3];
        q.NoteItem(again.Kind, again.Project, again.Item);
        Eq((20, again.Item, 1), (q.RecentItems.Count, q.RecentItems[0].Item, q.Recent.Count), "at most 20 beside the files, each once");
        Eq(20, new QuickAccessStore(folder, []).RecentItems.Count, "read back");
        q.SetRecording(false);
        q.NoteItem("note", Guid.NewGuid(), Guid.NewGuid());
        Eq((0, 0), (q.RecentItems.Count, q.Recent.Count), "off: cleared, and nothing more is kept");

        string leaf = NewDir("s630-leaf"), files = NewDir("s630-files"), root = NewDir("s630-notes"), txt = Path.Combine(files, "訪談錄音.txt"), exe = Path.Combine(files, "工具.exe");
        S621Write(txt);
        S621Write(exe);
        SaveNote(root, "手寫一", "x");
        var project = S630Seed(leaf, files);
        var ran = new List<string>();
        var records = Records413("t470", new Clock413(), out _);
        var plain = Services(NotesEnv([root], out _), NewDir("s630-shell"), records: records, openInSystem: ran.Add);
        var (window, vm, view) = Open(new ShellServices
        {
            Records = records, OpenInSystem = ran.Add, Notes = plain.Notes, Camera = plain.Camera, RestoreCameraTempRoot = plain.RestoreCameraTempRoot, Settings = plain.Settings,
            LocateAlgo = plain.LocateAlgo, AlgoSessionBase = plain.AlgoSessionBase, AlgoStartDelay = null, HandwritingUserData = plain.HandwritingUserData, CreateNotes = plain.CreateNotes,
            EngineStatus = plain.EngineStatus, LeafBase = leaf, TempRoot = NewDir("s630-temp"), RecycleBin = new S621Bin(NewDir("s630-bin")),
        });
        S630Only(vm, root);
        try
        {
            var (_, pvm) = ShowProjects(vm, view);
            Eq(0, vm.Quick.RecentItems.Count, "showing the page opens nothing");
            S624Await(pvm, pvm.Select(pvm.Rows.Single(r => r.Project?.Id.Value == project)));
            S624Await(pvm, pvm.OpenNoteAsync(pvm.Content!.Notes.Single(n => n.Title == "整理")));
            var (_, notes) = S629Notes(vm, view);
            notes.OpenCardCommand.Execute(notes.VisibleCards.Single(c => c.Title == "手寫一"));
            Pump(() => notes.Detail is { Loading: false }, 30);
            vm.Quick.NoteFile(txt);
            vm.Quick.NoteFile(exe);
            var kept = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(vm.ExplorerData, "quick.json")))!["items"]!.AsArray();
            True(kept.Count == 2 && kept.All(i => string.Join(",", i!.AsObject().Select(x => x.Key)) == "kind,project,item,last"), "ids and times only, no title: " + kept.ToJsonString());

            vm.Navigate(ShellViewModel.Home);
            List<Button> Home() => Enumerable.Range(0, 8).Select(i => Find413(view.CurrentPage!, ShellView.HomeNames.RecentPrefix + i)).OfType<Button>().ToList();
            string Names() => string.Join(",", Home().Select(b => Avalonia.Automation.AutomationProperties.GetName(b)));
            const string all = "工具.exe,訪談錄音.txt,手寫一.tnote,整理,論文訪談";
            Pump(() => Names() == all, 30);
            Eq(all, Names(), "the home page, newest first");
            vm.Search.Open();
            Pump(() => vm.Search.Recent is { Count: 5 });
            Eq(all, string.Join(",", vm.Search.Choices.Select(c => c.Title)), "the panel, with nothing typed");
            vm.Search.Close();
            void Press(int i)
            {
                ((MenuFlyout)Home()[i].Flyout!).Items.OfType<MenuItem>().Single(m => m.Name == ShellView.HomeNames.RecentOpen).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                Pump(() => true);
            }
            Press(1);
            Eq(txt, string.Join("|", ran), "開啟: with Windows' program");
            Pump(() => Names().StartsWith("訪談錄音.txt,工具.exe", StringComparison.Ordinal));
            Press(1);
            Pump(() => vm.CurrentKey == ShellViewModel.ExplorerKey && vm.Explorer is { Loading: false, Selected.Count: 1 }, 30);
            Eq((1, "工具.exe"), (ran.Count, vm.Explorer!.Selected[0].Name), "a program is shown in its folder, not run");
            var start = vm.Explorer.Home();
            Pump(() => start.IsCompleted && !vm.Explorer.Loading);
            Eq(S630Sorted("工具.exe", "手寫一.tnote", "訪談錄音.txt"), S630Sorted(vm.Explorer.Items.Where(i => !i.IsFolder).Select(i => i.Name).ToArray()), "the files view: the files of the same record");
            vm.Navigate(ShellViewModel.Home);
            Pump(() => Names().Contains("整理", StringComparison.Ordinal));
            Press(3);
            Pump(() => vm.CurrentKey == ShellViewModel.ProjectsKey && pvm is { Busy: false, OpenNote: not null }, 30);
            Eq("整理", pvm.OpenNote!.Title, "a 文件筆記 opens in its project");

            using (var s = WorkspaceService.Open(leaf, NewDir("s630-temp")).Value) S630Archive(s, project);
            File.Move(txt, Path.Combine(NewDir("s630-away"), "x.txt"));
            vm.Navigate(ShellViewModel.Home);
            Pump(() => Home().Count == 2, 30);
            Eq("工具.exe,手寫一.tnote", Names(), "an archived project, its note and a missing file are not shown");
            records.History.SetEnabled(false);
            vm.Navigate(ShellViewModel.HistoryKey);
            vm.Navigate(ShellViewModel.Home);
            Pump(() => Find413(view.CurrentPage!, ShellView.HomeNames.RecentEmpty) is not null, 10);
            Eq(0, Home().Count, "the history off: not on the home page");
            records.History.SetEnabled(true);
            vm.Quick.ClearHistory();
            Pump(() => (Find413(view.CurrentPage!, ShellView.HomeNames.RecentEmpty) as TextBlock)?.Text == vm.T("recent.none"), 10);
            Eq((vm.T("recent.none"), 0), ((Find413(view.CurrentPage!, ShellView.HomeNames.RecentEmpty) as TextBlock)?.Text, vm.Search.Search.Recent(20).Count), "cleared everywhere");
            True(File.Exists(exe), "no file was touched");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T471 (G7 A): the panel and its buttons in light and dark, in English and in a small window.</summary>
    private static void T471SearchLook()
    {
        string leaf = NewDir("s630-leaf"), files = NewDir("s630-files"), root = NewDir("s630-notes");
        S621Write(Path.Combine(files, "訪談錄音.txt"));
        for (int i = 0; i < 40; i++) S621Write(Path.Combine(files, "一個很長很長很長很長的資料夾名稱", $"訪談 {i:00} " + new string('長', 60) + ".txt"));
        SaveNote(root, "訪談手寫", "x");
        S630Seed(leaf, files);
        foreach (string theme in new[] { ShellSettings.ThemeLight, ShellSettings.ThemeDark })
        {
            var (window, vm, view) = OpenS69(leaf);
            S630Only(vm, root);
            try
            {
                vm.Prefs.Theme = theme;
                vm.SetLanguage(ShellText.En);
                foreach (int width in new[] { 1280, 900 })
                {
                    window.Width = width;
                    window.Height = width == 900 ? 620 : 820;
                    Pump(() => Math.Abs(view.Bounds.Width - width) < 2);
                    foreach (var (key, name) in new[] { (ShellViewModel.Home, SN.HomeOpen), (ShellViewModel.ExplorerKey, SN.Open) })
                    {
                        vm.Navigate(key);
                        Pump(() => S621Has(view, name));
                        Pump(() => true);
                        var b = BoxIn(Named<Control>(view, name), view);
                        True(b.X >= 0 && b.Right <= width + 1 && b.Width > 60, $"{name} is inside at {width}: {b}");
                    }
                    var tabs = view.GetVisualDescendants().OfType<RadioButton>().Where(r => r.IsEffectivelyVisible && r.Name?.StartsWith("PageTab_", StringComparison.Ordinal) == true).ToList();
                    True(tabs.Count == 3 && tabs.All(t => BoxIn(t, view).Right <= BoxIn(Named<Control>(view, SN.Open), view).X), "beside the tabs at " + width);
                    S630Find(vm, "訪談" + (width == 900 ? " " : ""));
                    Pump(() => S621Has(view, SN.MorePrefix + FoundGroup.Files));
                    Pump(() => true);
                    var card = Named<Control>(view, SN.Card);
                    var box = BoxIn(card, view);
                    True(card is Border { Background: ISolidColorBrush { Color.A: 255 }, BorderBrush: not null }, "the page does not show through the panel");
                    vm.Search.Move(1);
                    Pump(() => card.GetVisualDescendants().OfType<Button>().Any(b => b.Name?.StartsWith(SN.RowPrefix, StringComparison.Ordinal) == true && b.Background is ISolidColorBrush { Color.A: 255 }));
                    True(card.GetVisualDescendants().OfType<Button>().Count(b => b.Name?.StartsWith(SN.RowPrefix, StringComparison.Ordinal) == true && b.Background is ISolidColorBrush { Color.A: 255 }) == 1, "the chosen row is marked");
                    True(box.X >= 0 && box.Right <= width && box.Bottom <= view.Bounds.Height, $"the panel is inside at {width}: {box}");
                    True(card.GetVisualDescendants().OfType<Button>().Where(b => b.Name?.StartsWith(SN.RowPrefix, StringComparison.Ordinal) == true).All(b => BoxIn(b, view).Right <= box.Right), "no row is wider");
                    var bad = ContrastFailures(card, theme + "/search", out int n, out _);
                    True(n > 0 && bad.Count == 0, string.Join("; ", bad));
                    var said = card.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
                    True(said.Contains("Projects (1)") && said.Any(t => t.StartsWith("Document note・", StringComparison.Ordinal)), "English: " + string.Join("|", said.Take(8)));
                    vm.Search.Close();
                }
            }
            finally { Close(window, vm); }
        }
    }
}
