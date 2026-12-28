extern alias leafcore;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Explorer;
using DuplexScanPDF.Shell.UI.Projects;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Workspace;
using EN = DuplexScanPDF.Shell.UI.Explorer.ExplorerPage.Names;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    /// <summary>T797 (H11 A, the user chose 新增檔案連結區塊 2026-12-25): 加到筆記 ▸ lists the project's 文件筆記 for its files (not for a folder);
    /// the file becomes a source of the project once (it is only read) and a link block at the end of the note (the source_embed kind the
    /// format already had); the note shows the file's name and where it is, and 開啟檔案 opens it in Leaf.</summary>
    private static void T797AddToNote()
    {
        string leaf = NewDir("s683h-leaf"), files = NewDir("s683h-files");
        S621Write(Path.Combine(files, "sub", "a.txt"), "aaa");
        Directory.CreateDirectory(Path.Combine(files, "sub", "deep"));
        var opened = new List<string>();
        var (window, vm, page, pvm, _, p) = S610Open(leaf, files, writable: false, openInSystem: opened.Add);
        try
        {
            using (var s = WorkspaceService.Open(leaf, NewDir("s683h-temp")).Value)
            {
                True(s.Notes.Create(p.Id, "會議", [NoteEditing.Paragraph(null, "開頭")]).Ok, "a note");
                True(s.Notes.Create(p.Id, "報告", [NoteEditing.Paragraph(null, "x")]).Ok, "another");
            }
            var (epage, ex) = S623Explorer(window, vm);
            S621Go(ex, Path.Combine(files, "sub"));
            S623Pick(ex, "deep");
            True(!epage.MenuFor(onItem: true).Items.OfType<MenuItem>().Any(m => m.Name == EN.MenuItem("add_note")), "a folder: no 加到筆記");
            S623Pick(ex, "a.txt");
            var menu = epage.MenuFor(onItem: true);
            var add = S683hIn(menu, "add_note");
            Eq("報告,會議", string.Join(",", add.Items.OfType<MenuItem>().Select(m => (string)m.Header!).Order(StringComparer.Ordinal)), "the project's notes");
            S683hClick(add.Items.OfType<MenuItem>().Single(m => (string)m.Header! == "會議"));
            Pump(() => ex.Message.Length > 0, 20);
            Eq(string.Format(System.Globalization.CultureInfo.CurrentCulture, vm.T("explorer.done.added_note"), 1, "會議"), ex.Message, "said");
            Eq(@"sub\a.txt", string.Join(",", S623Sources(leaf, p.Id).Select(x => x.RelativePath.Replace('/', '\\'))), "a source of the project now");
            S683hClick(S683hIn(epage.MenuFor(onItem: true), "add_note").Items.OfType<MenuItem>().Single(m => (string)m.Header! == "會議"));
            Pump(() => ex.Working == 0, 20);
            Eq(1, S623Sources(leaf, p.Id).Count, "registered once");
            SourceId source;
            using (var s = WorkspaceService.Open(leaf, NewDir("s683h-temp")).Value)
            {
                source = s.Content(p.Id).Value.Sources.Single().Source.Id;
                var note = s.Notes.AllNotes().Value.Single(n => n.Title == "會議");
                var blocks = s.Notes.Open(note.Id).Value.Document.Blocks;
                Eq("paragraph,source_embed,source_embed", string.Join(",", blocks.Select(b => b.Kind)), "two links at the end");
                Eq("source:" + LeafIds.Format(source), NoteEditing.Text(blocks[^1], "source_ref"), "to the source");
            }

            vm.Navigate(ShellViewModel.ProjectsKey);
            Pump(() => vm.CurrentKey == ShellViewModel.ProjectsKey);
            S624Await(pvm, pvm.Refresh());
            S624Await(pvm, pvm.OpenNoteAsync(pvm.Content!.Notes.Single(n => n.Title == "會議")));
            Pump(() => pvm.NoteBlocks.Count == 3 && pvm.NoteBlocks[2].SourceLabel is not null, 20);
            string at = Path.Combine(files, "sub", "a.txt");
            Eq("a.txt  ·  " + at, pvm.NoteBlocks[2].SourceLabel, "the file's name and where it is");
            Named<RadioButton>(page, ProjectsPage.Names.TabNotes).IsChecked = true;
            Pump(() => !pvm.Busy && pvm.Tab == 2);
            Pump(() => S69Text(page, S611Row(2, "Text")) == "a.txt  ·  " + at, 10);
            True(Named<Button>(page, S611Row(2, "OpenLink")).IsEffectivelyVisible, "開啟檔案");
            S624Await(pvm, pvm.OpenBlockSource(2));
            Pump(() => vm.CurrentKey == ShellViewModel.WorkbenchKey || opened.Contains(at), 20);
            True(vm.CurrentKey == ShellViewModel.WorkbenchKey || opened.Contains(at), "opened in Leaf");

            // S6.83h check (the user saw r1 still shown): the note open in the 專案 page shows a new link without reopening it
            Eq(3, pvm.NoteBlocks.Count, "still open with three blocks");
            var (epage3, ex3) = S623Explorer(window, vm);
            S621Go(ex3, Path.Combine(files, "sub"));
            S623Pick(ex3, "a.txt");
            S683hClick(S683hIn(epage3.MenuFor(onItem: true), "add_note").Items.OfType<MenuItem>().Single(m => (string)m.Header! == "會議"));
            Pump(() => pvm.NoteBlocks.Count == 4 && !pvm.Busy, 20);
            Eq("paragraph,source_embed,source_embed,source_embed", string.Join(",", pvm.NoteBlocks.Select(b => b.Kind)), "read again");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T798 (S6.83h check with the user, 2026-12-25): a real click on a row's blank part, then F2 renames it (the keys go to the
    /// list, not "這一頁不能用 F2"); in the left pane a folder with none inside has no grey block; 全選 does not scroll the list.</summary>
    private static void T798ClickThenKeys()
    {
        var (window, vm, page, w) = S683gExplorer("s683h-keys", 30);
        try
        {
            var list = page.ShownList;
            var r2 = S683gRow(page, 2);
            Named<TextBox>(page, EN.SearchBox).Focus();          // the focus is elsewhere first, as after using the search box
            Pump(() => true);
            var at = list.TranslatePoint(new Point(r2.X + r2.Width * 0.6, r2.Center.Y), window)!.Value;
            window.MouseDown(at, Avalonia.Input.MouseButton.Left);
            window.MouseUp(at, Avalonia.Input.MouseButton.Left);
            Pump(() => true);
            Eq("f02", S683gChosen(vm), "the row is chosen");
            S683eAllow(vm);
            S683gKey(window, Avalonia.Input.PhysicalKey.F2);
            True(vm.Renaming is { Name: "f02.txt" }, "F2 renames it");
            S683gKey(window, Avalonia.Input.PhysicalKey.Escape);
            True(vm.Renaming is null, "Esc leaves it");

            // 全選 keeps the list where it was
            var scroll = list.GetVisualDescendants().OfType<ScrollViewer>().First();
            var before = scroll.Offset;
            vm.SetOption("checks", true);
            Pump(() => true);
            var all = Named<CheckBox>(page, EN.CheckAll);
            all.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump(() => true);
            Eq(30, vm.Selected.Count, "all chosen");
            Eq(before, scroll.Offset, "the list did not move");

            // a folder with none inside: an empty, see-through space before its name
            var empties = page.GetVisualDescendants().OfType<Button>().Where(b => b.Name?.EndsWith("_Expand", StringComparison.Ordinal) == true && !b.IsEnabled).ToList();
            True(empties.Count > 0, "a place with none inside is shown");
            True(empties.All(b => !b.IsVisible || b.Opacity == 0), "no grey block (a disabled button is drawn grey whatever its background)");
        }
        finally { S621Close(window, vm); }

        // the same in the whole program's window, where the line 「這一頁不能用 F2」 comes from
        var (win, svm, view, sw) = S683gShell("s683h-keys-shell");
        try
        {
            for (int i = 0; i < 5; i++) S621Write(Path.Combine(sw.Free, $"f{i:00}.txt"));
            svm.Navigate(ShellViewModel.ExplorerKey);
            Pump(() => svm.Explorer is { Loading: false }, 30);
            var ex = svm.Explorer!;
            S621Go(ex, sw.Free);
            var epage = win.GetVisualDescendants().OfType<ExplorerPage>().First(p => p.IsEffectivelyVisible);
            Pump(() => ex.Items.Count == 5 && epage.ShownList.GetRealizedContainers().Any(), 30);
            S683eAllow(ex);
            // the focus where the user had it: the address box, then 檢視選項 ▾
            S683gKey(win, Avalonia.Input.PhysicalKey.L, Avalonia.Input.RawInputModifiers.Control);
            S683gKey(win, Avalonia.Input.PhysicalKey.Escape);
            var r1 = S683gRow(epage, 1);
            var at = epage.ShownList.TranslatePoint(new Point(r1.X + r1.Width * 0.6, r1.Center.Y), win)!.Value;
            win.MouseDown(at, Avalonia.Input.MouseButton.Left);
            win.MouseUp(at, Avalonia.Input.MouseButton.Left);
            Pump(() => true);
            Eq("f01", S683gChosen(ex), "chosen in the program's window");
            S683gKey(win, Avalonia.Input.PhysicalKey.F2);
            True(ex.Renaming is { Name: "f01.txt" }, "F2 renames there too, not " + view.ToastText);
            S683gKey(win, Avalonia.Input.PhysicalKey.Escape);
            // with the keyboard focus lost (as the user had it): the window still gives F2 to the files view
            win.Focus();
            Pump(() => true);
            S683gKey(win, Avalonia.Input.PhysicalKey.F2);
            True(ex.Renaming is { Name: "f01.txt" }, "F2 renames there too, not " + view.ToastText);
            S683gKey(win, Avalonia.Input.PhysicalKey.Escape);
        }
        finally { Close(win, svm); }
    }
}
