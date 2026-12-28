extern alias leafcore;

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.UI;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Notes.UI.Views;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Projects;
using leafcore::Leaf.Workspace;
using N = DuplexScanPDF.Notes.UI.Views.NotesNames;
using PN = DuplexScanPDF.Shell.UI.Projects.ProjectsPage.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.29 T461-T465 (spec _handoff/S6_29_ONE_NOTES_LIST_SPEC_zh_TW.md, F1-F7 A): handwritten notes and the
/// projects' 文件筆記 in one list.</summary>
internal static partial class Program
{
    private static (MainView Main, AllNotesViewModel Notes) S629Notes(ShellViewModel vm, ShellView view, string? root = null)
    {
        int reads = vm.Notes?.DocumentReads ?? 0;
        vm.Navigate(ShellViewModel.NotesKey);
        var notes = vm.Notes!;
        if (root is not null && !notes.Roots.Contains(root)) Eq(null, notes.AddRoot(root), "the notes folder");
        Pump(() => !notes.IsLoading && notes.DocumentReads > reads, 30);
        if (root is not null)
        {
            var scan = notes.LoadAsync();
            Pump(() => scan.IsCompleted && !notes.IsLoading, 30);
        }
        return (view.CurrentPage as MainView ?? view.CurrentPage!.GetVisualDescendants().OfType<MainView>().First(), notes);
    }

    private static string S629Titles(AllNotesViewModel notes) => string.Join(",", notes.VisibleCards.Select(c => c.Title));

    private static void S629Filter(MainView main, string name)
    {
        MouseClick((Window)TopLevel.GetTopLevel(main)!, Named<Control>(main, name));
        Pump(() => true);
    }

    /// <summary>T461 (F1-F3, F6 A): no database is made and no worker started by the list; both kinds together by time and
    /// title; the filters; the search looks in titles and text; archived notes and projects are left out; nothing of a
    /// 文件筆記 is written to the notes' index.</summary>
    private static void T461OneNotesList()
    {
        string leaf = NewDir("s629-leaf"), root = NewDir("s629-notes");
        Directory.Delete(leaf);
        SaveNote(root, "丙手寫", "手寫的內容");
        int workers = 0;
        var (window, vm, view) = OpenS69(leaf, worker: _ => { workers++; return null; });
        try
        {
            var (main, notes) = S629Notes(vm, view, root);
            Eq(("丙手寫", false, 0), (S629Titles(notes), Directory.Exists(leaf), workers), "no database: handwritten notes only, and none is made");
            True(!notes.DocumentsFailed && notes.VisibleCards[0].KindLabel == "", "nothing to say, the card as before");

            Guid old;
            using (var s = WorkspaceService.Open(leaf, NewDir("s629-temp")).Value)
            {
                var ws = s.CreateWorkspace("群組").Value;
                var p = s.CreateProject(ws.Id, null, "論文").Value;
                True(s.Notes.Create(p.Id, "甲文件", [NoteEditing.Paragraph(null, "訪談的重點")]).Ok, "a note");
                var q = s.CreateProject(ws.Id, null, "舊的").Value;
                old = s.Notes.Create(q.Id, "封存的", [NoteEditing.Paragraph(null, "訪談")]).Value.Id.Value;
                True(s.Archive(q.Id, q.Revision).Ok, "an archived project");
            }
            vm.Navigate(ShellViewModel.HistoryKey);
            Pump(() => true);
            (main, notes) = S629Notes(vm, view);
            Pump(() => notes.VisibleCards.Count == 2);
            Eq(("甲文件,丙手寫", "2", 0), (S629Titles(notes), notes.CountText, workers), "both, the newest first; no worker");
            True(vm.Projects is null, "the 專案 page was not made");
            Eq(("文件", "專案：論文", "手寫"), (notes.VisibleCards[0].KindLabel, notes.VisibleCards[0].PlaceText, notes.VisibleCards[1].KindLabel), "what they are");
            True(notes.VisibleCards[0].PreviewText == "訪談的重點" && notes.VisibleCards.All(c => c.Document?.Id != old), "its text; the archived project's is not there");
            SaveNote(root, "乙手寫", "訪談記錄");
            var scan = notes.LoadAsync();
            Pump(() => scan.IsCompleted);
            notes.Sort = NotesSort.Title;
            Eq(string.Join(",", new[] { "甲文件", "乙手寫", "丙手寫" }.Order(StringComparer.CurrentCultureIgnoreCase)), S629Titles(notes), "by title, mixed");
            S629Filter(main, N.FilterDocument);
            Eq(("甲文件", "1 / 3"), (S629Titles(notes), notes.CountText), "文件");
            S629Filter(main, N.FilterHandwritten);
            True(notes.VisibleCards.Count == 2 && notes.VisibleCards.All(c => c.Document is null), "手寫");
            S629Filter(main, N.FilterRecent);
            Eq(3, notes.VisibleCards.Count, "最近 7 天 has both");
            S629Filter(main, N.FilterPdf);
            Eq(0, notes.VisibleCards.Count, "PDF has none");
            S629Filter(main, N.FilterAll);
            notes.SearchText = "訪談";
            Pump(() => notes.VisibleCards.Count == 2);
            True(notes.VisibleCards.Any(c => c.Title == "甲文件") && notes.VisibleCards.Any(c => c.Title == "乙手寫"), "the search finds both by their text");
            notes.SearchText = "甲文";
            Pump(() => notes.VisibleCards.Count == 1);
            Eq("甲文件", S629Titles(notes), "and by the title");
            notes.SearchText = "";
            Pump(() => notes.VisibleCards.Count == 3);
            Eq(2, notes.Entries.Count, "what is saved as the notes' index has the handwritten ones only");
            foreach (bool list in new[] { true, false })
            {
                notes.IsListMode = list;
                Pump(() => true);
                True(main.GetVisualDescendants().OfType<Button>().Any(b => b.IsEffectivelyVisible && AutomationProperties.GetName(b)?.Contains("文件，專案：論文", StringComparison.Ordinal) == true), "read aloud, list " + list);
            }
        }
        finally { Close(window, vm); }
    }

    /// <summary>T462 (F4 A): a 文件筆記 opens in its project's editor, with 回到所有筆記; the filter, the search and the place in
    /// the list are kept; another note that is not saved asks first, and one not saved stays when going back.</summary>
    private static void T462OpenAndBack()
    {
        string leaf = NewDir("s629-leaf"), root = NewDir("s629-notes"), folder = NewDir("s629-files");
        SaveNote(root, "手寫", "x");
        var (window, vm, page, pvm, seed, p) = S610Open(leaf, folder, writable: false);
        try
        {
            var view = S628View(window);
            using (var s = WorkspaceService.Open(leaf, NewDir("s629-temp")).Value)
                for (int i = 0; i < 60; i++) True(s.Notes.Create(p.Id, $"文件 {i:00}", [NoteEditing.Paragraph(null, "內容")]).Ok, "a note");
            var (main, notes) = S629Notes(vm, view, root);
            Pump(() => notes.VisibleCards.Count == 61);
            notes.Sort = NotesSort.Title;
            S629Filter(main, N.FilterDocument);
            notes.IsSearchOpen = true;
            notes.SearchText = "內容";
            Pump(() => notes.VisibleCards.Count == 60);
            var scroll = Named<ScrollViewer>(main, "CardScroller");
            scroll.Offset = new Vector(0, 900);
            Pump(() => scroll.Offset.Y > 800);
            double at = scroll.Offset.Y;
            void Open(string title)
            {
                notes.OpenCardCommand.Execute(notes.VisibleCards.Single(c => c.Title == title));
                Pump(() => vm.CurrentKey == ShellViewModel.ProjectsKey && !pvm.Busy);
                page = (ProjectsPage)view.CurrentPage!;
                S628Settle(page);
            }
            bool Back() => S627Seen(page, NoteEditorView.Names.BackToNotes);
            Open("文件 30");
            Eq(("文件 30", 2, true), (pvm.OpenNote!.Title, pvm.Tab, Back()), "opened in the project's editor");
            int reads = notes.DocumentReads;
            S69Click(page, NoteEditorView.Names.BackToNotes);
            Pump(() => notes.DocumentReads > reads);
            Pump(() => true);
            Eq((ShellViewModel.NotesKey, NotesFilter.Document, "內容", 60), (vm.CurrentKey, notes.Filter, notes.SearchText, notes.VisibleCards.Count), "back, as it was");
            True(Math.Abs(scroll.Offset.Y - at) < 2, $"at the same place: {scroll.Offset.Y} {at}");

            Open("文件 30");
            pvm.AddBlock(0, "paragraph");
            True(pvm.NoteDirty, "a change that is not saved");
            S69Click(page, NoteEditorView.Names.BackToNotes);
            True(pvm.NoteDirty && vm.CurrentKey == ShellViewModel.NotesKey, "kept while in the list");
            Open("文件 30");
            True(pvm.NoteDirty && pvm.Ask == NoteAsk.None && Back(), "the same note again: the change is there");
            S69Click(page, NoteEditorView.Names.BackToNotes);
            Open("文件 31");
            True(pvm.Ask == NoteAsk.Unsaved && pvm.OpenNote!.Title == "文件 30" && pvm.NoteDirty && pvm.Tab == 2, "another one asks first");
            S69Click(page, NoteEditorView.Names.AskSave);
            Pump(() => pvm.OpenNote?.Title == "文件 31" && !pvm.Busy);
            True(Back(), "then it is opened");
            S69Click(page, NoteEditorView.Names.BackToNotes);
            Pump(() => notes.VisibleCards.Count == 60);

            page = S628Project(vm, view);
            S624Await(pvm, pvm.OpenNoteAsync(pvm.Content!.Notes.Single(n => n.Title == "文件 05")));
            True(!Back(), "a note opened in the project has no way back to a list it did not come from");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T463 (F5 A): 新增… makes a handwritten note in the first notes folder (never over a file that is there) or a
    /// 文件筆記 in the chosen project, and opens it; without a title or a project it says what is missing.</summary>
    private static void T463NewNote()
    {
        string leaf = NewDir("s629-leaf"), root = NewDir("s629-notes");
        Directory.Delete(leaf);
        SaveNote(root, "手寫", "x");
        var (window, vm, view) = OpenS69(leaf);
        try
        {
            var (main, notes) = S629Notes(vm, view, root);
            True(!S627Seen(main, N.NewTitle), "closed at first");
            S621Click(main, N.New);
            Pump(() => S627Seen(main, N.NewTitle));
            var title = Named<TextBox>(main, N.NewTitle);
            string Said(string name) => Named<TextBlock>(main, name).Text ?? "";
            True(Said(N.NewHint).Contains(root, StringComparison.Ordinal), "where it goes: " + Said(N.NewHint));
            S621Click(main, N.NewMake);
            Pump(() => S627Seen(main, N.NewProblem));
            Eq("請輸入標題。", Said(N.NewProblem), "no title");
            string[] before = Directory.GetFiles(root);
            string sha = Sha(before.Single());
            for (int i = 0; i < 2; i++)
            {
                if (i > 0) S621Click(main, N.New);
                title.Text = Path.GetFileNameWithoutExtension(before[0]);
                Pump(() => true);
                S621Click(main, N.NewMake);
                Pump(() => notes.Detail is { Loading: false }, 30);
                Eq((i + 2, false), (Directory.GetFiles(root).Length, notes.IsNewOpen), "made and opened");
                notes.CloseDetailCommand.Execute(null);
                Pump(() => notes.IsGridOpen);
            }
            Eq(sha, Sha(before[0]), "the file with that name is as it was");

            S621Click(main, N.New);
            Named<RadioButton>(main, N.NewDocument).IsChecked = true;
            Pump(() => notes.NewIsDocument);
            True(!Named<Button>(main, N.NewMake).IsEffectivelyEnabled && Said(N.NewHint).Contains("檔案和專案", StringComparison.Ordinal) && !Directory.Exists(leaf), "no project yet, and no database made");
            S621Key(title, Avalonia.Input.Key.Escape, KeyModifiers.None);
            Pump(() => !notes.IsNewOpen);

            using var s = WorkspaceService.Open(leaf, NewDir("s629-temp")).Value;
            var ws = s.CreateWorkspace("群組").Value;
            var p = s.CreateProject(ws.Id, null, "論文").Value;
            var q = s.CreateProject(ws.Id, null, "實驗").Value;
            S621Click(main, N.New);
            Pump(() => notes.NewProjects.Count == 2 && S627Seen(main, N.NewProject));
            var box = Named<ComboBox>(main, N.NewProject);
            box.SelectedIndex = notes.NewProjects.ToList().FindIndex(x => x.Name == "群組／實驗");
            title.Text = "新的文件";
            Pump(() => notes.NewProject?.Id == q.Id.Value);
            S621Key(title, Avalonia.Input.Key.Enter, KeyModifiers.None);
            Pump(() => vm.CurrentKey == ShellViewModel.ProjectsKey && vm.Projects is { Busy: false, OpenNote: not null }, 30);
            Eq(("新的文件", "實驗"), (vm.Projects!.OpenNote!.Title, vm.Projects.Project!.Name), "made in that project and opened");
            Eq((0, 1), (s.Content(p.Id).Value.Notes.Count, s.Content(q.Id).Value.Notes.Count), "once");
            True(S627Seen(view.CurrentPage!, NoteEditorView.Names.BackToNotes), "with the way back");
            (main, notes) = S629Notes(vm, view);
            Pump(() => notes.VisibleCards.Any(c => c.Title == "新的文件"));
            True(!notes.IsNewOpen, "in the list, the panel closed");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T464 (F6 A): a database that cannot be read: the handwritten notes are shown and a line says so; the file is not
    /// changed. The notes program alone has no 文件筆記, no new filters and no 新增….</summary>
    private static void T464NotesWithoutProjects()
    {
        string leaf = NewDir("s629-leaf"), root = NewDir("s629-notes"), db = Path.Combine(leaf, "catalog", "leaf.sqlite");
        SaveNote(root, "手寫", "x");
        S621Write(db, "this is not a database, and it stays as it is");
        string sha = Sha(db);
        var (window, vm, view) = OpenS69(leaf);
        try
        {
            var (main, notes) = S629Notes(vm, view, root);
            Pump(() => S627Seen(main, N.DocumentsProblem));
            Eq(("手寫", sha), (S629Titles(notes), Sha(db)), "the handwritten notes, and the file as it was");
        }
        finally { Close(window, vm); }

        var (alone, own) = NotesModule.Create(NotesEnv([root], out _));
        var w = new Window { Width = 1000, Height = 700, Content = alone };
        w.Show();
        try
        {
            Pump(() => !own.IsLoading && own.VisibleCards.Count == 1, 30);
            var main = (MainView)alone;
            foreach (string name in new[] { N.New, N.FilterHandwritten, N.FilterDocument, N.NewTitle, N.DocumentsProblem }) True(!S627Seen(main, name), "the notes program has no " + name);
            Eq(("", "正常", 0), (own.VisibleCards[0].KindLabel, own.VisibleCards[0].StatusLabel, own.DocumentReads), "its cards are as before");
        }
        finally { w.Close(); own.Dispose(); }
    }

    /// <summary>T465 (F7 A): a thousand 文件筆記 (the longest stall counts like everywhere), read again only where changed; the
    /// page in light and dark, in English and in a small window.</summary>
    private static void T465NotesListLook()
    {
        string leaf = NewDir("s629-leaf"), root = NewDir("s629-notes");
        SaveNote(root, "手寫", "x");
        using (var s = WorkspaceService.Open(leaf, NewDir("s629-temp")).Value)
        {
            var ws = s.CreateWorkspace("群組").Value;
            var p = s.CreateProject(ws.Id, null, "一個名稱很長很長很長很長很長的專案").Value;
            for (int i = 0; i < 1000; i++) True(s.Notes.Create(p.Id, $"文件 {i:000}", [NoteEditing.Paragraph(null, new string('字', 500))]).Ok, "a note");
        }
        foreach (string theme in new[] { ShellSettings.ThemeLight, ShellSettings.ThemeDark })
        {
            var (window, vm, view) = OpenS69(leaf);
            try
            {
                vm.Prefs.Theme = theme;
                vm.SetLanguage(ShellText.En);
                var (main, notes) = S629Notes(vm, view, root);
                Pump(() => notes.VisibleCards.Count == 1001, 60);
                var first = notes.VisibleCards[0];
                var again = notes.LoadDocumentsAsync();
                Pump(() => again.IsCompleted, 30);
                True(ReferenceEquals(first, notes.VisibleCards[0]), "nothing changed: the same cards");
                S621Click(main, N.New);
                Named<RadioButton>(main, N.NewDocument).IsChecked = true;
                Pump(() => S627Seen(main, N.NewProject));
                foreach (int width in new[] { 1280, 900 })
                {
                    window.Width = width;
                    window.Height = width == 900 ? 620 : 820;
                    Pump(() => Math.Abs(view.Bounds.Width - width) < 2);
                    Pump(() => true);
                    var header = Named<Control>(main, N.Header);
                    var bad = ContrastFailures(main, theme + "/notes", out int n, out _);
                    True(n > 0 && bad.Count == 0, string.Join("; ", bad));
                    foreach (string name in new[] { N.New, N.ImportPdf, N.SearchToggle, N.ViewPills, N.FilterDocument, N.NewTitle, N.NewProject, N.NewMake, N.NewCancel, N.NewHint })
                    {
                        var c = Named<Control>(main, name);
                        var box = BoxIn(c, main);
                        True(box.X >= 0 && box.Right <= main.Bounds.Width + 1 && box.Bottom <= main.Bounds.Height, $"{name} is inside at {width}: {box}");
                    }
                    True(BoxIn(Named<Control>(main, N.ViewPills), main).X >= BoxIn(Named<Control>(main, N.SearchToggle), main).Right - 1, "the header's buttons do not overlap at " + width);
                }
                Eq("New…", Named<LeafButton>(main, N.New).Text, "English");
                True(notes.VisibleCards[0].PlaceText.StartsWith("Project: ", StringComparison.Ordinal) && notes.VisibleCards[0].KindLabel == "Documents", "English cards");
            }
            finally { Close(window, vm); }
        }
    }
}
