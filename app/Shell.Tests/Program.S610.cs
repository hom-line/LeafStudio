extern alias leafcore;

using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Input;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Projects;
using leafcore::Leaf.Blocks;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Registry;
using leafcore::Leaf.Workspace;
using EN = DuplexScanPDF.Shell.UI.Explorer.ExplorerPage.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.10 T323-T332 (spec _handoff/S6_10_WORKSPACE_FILES_SPEC_zh_TW.md 4.4): the 專案 page's file commands,
/// conflict choice, folder watching, preview, search box and workspace session, in the real shell (headless), on a
/// database and folders in temporary folders.</summary>
internal static partial class Program
{
    /// <summary>The shell on a new Leaf folder, project P made on the page and <paramref name="folder"/> added to it
    /// (writable when asked, through the page's own confirmation).</summary>
    private static (Window Window, ShellViewModel Vm, ProjectsPage Page, ProjectsViewModel Pvm, S69Seed Seed, ProjectInfo P) S610Open(
        string leaf, string folder, bool writable, Action<string>? openInSystem = null,
        UI.Explorer.IRecycleBin? bin = null, string? shellData = null, string? previewData = null)
    {
        var (window, vm, view) = OpenS69(leaf, openInSystem, bin: bin, shellData: shellData, previewData: previewData);
        var (page, pvm) = ShowProjects(vm, view);
        var seed = new S69Seed(leaf);
        var p = S69Project(page, pvm, seed);
        page.PickFolder = () => Task.FromResult<string?>(folder);
        S69Click(page, ProjectsPage.Names.AddFolder);
        if (writable)
        {
            S69Click(page, ProjectsPage.Names.MakeWritable);
            S69Click(page, ProjectsPage.Names.ConfirmWritable);
        }
        return (window, vm, page, pvm, seed, p);
    }

    /// <summary>S6.28: the page and its 檔案 tab have finished what they were doing.</summary>
    private static void S628Settle(ProjectsPage page)
    {
        var files = page.ViewModel.Files;
        for (int i = 0; i < 2; i++)
            Pump(() => !page.ViewModel.Busy && files is { Loading: false, Working: 0 }
                       && (!files.PreviewOpen || files.Selected.Count != 1 || files.Preview?.Item.FullPath == files.Selected[0].FullPath), 60);
    }

    /// <summary>Selects exactly these in the 檔案 tab's list.</summary>
    private static void S610SelectFiles(ProjectsPage page, params string[] names)
    {
        S628Settle(page);
        var list = Named<ListBox>(page, EN.List);
        list.SelectedItems!.Clear();
        foreach (var name in names) list.SelectedItems.Add(list.ItemsSource!.Cast<UI.Explorer.ExplorerItem>().Single(i => i.Name == name));
        S628Settle(page);
        Eq(names.Length, page.ViewModel.Files.Selected.Count, "selected " + string.Join(",", names));
    }

    private static void S628Click(ProjectsPage page, string name)
    {
        S621Click(page, name);
        S628Settle(page);
    }

    /// <summary>Presses an action of the 檔案 tab's rail, or an answer to its question.</summary>
    private static void S628Act(ProjectsPage page, string action) => S628Click(page, EN.Action(action));

    /// <summary>Opens a folder of the list, or goes one up.</summary>
    private static void S628Open(ProjectsPage page, string folder)
    {
        if (folder == "..") { S628Click(page, EN.Up); return; }
        S610SelectFiles(page, folder);
        S628Act(page, "open");
    }

    /// <summary>The name box of 改名 (and of a new folder).</summary>
    private static void S628Name(ProjectsPage page, string name)
    {
        Named<TextBox>(page, EN.RenameBox).Text = name;
        S628Act(page, "rename_ok");
    }

    private static string S628Said(ProjectsPage page) => Named<TextBlock>(page, EN.Message).Text ?? "";

    /// <summary>The 檔案 tab's rail, by action.</summary>
    private static string S628Rail(ProjectsPage page)
    {
        Pump(() => true);
        var rail = Named<Border>(page, EN.Rail);
        return !rail.IsEffectivelyVisible ? "" : string.Join(",", ((Panel)rail.Child!).Children.Where(c => c.IsVisible && !string.IsNullOrEmpty(c.Name))
            .Select(c => c.Name!.Replace(EN.Action(""), "", StringComparison.Ordinal).Replace("Explorer_", "", StringComparison.Ordinal)));
    }

    private static void S610Type(ProjectsPage page, string name, string text) => Named<TextBox>(page, name).Text = text;

    private static string S610Names(ProjectsViewModel pvm) => string.Join(",", pvm.Listing!.Entries.Select(e => e.Name));

    // ------------------------------------------------------------------ T323 a read-only folder; 改成可以寫入 asks first (X2 A)

    private static void T323ReadOnly()
    {
        string leaf = NewDir("s610-leaf"), folder = NewDir("s610-files");
        File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
        var (window, vm, page, pvm, seed, _) = S610Open(leaf, folder, writable: false);
        try
        {
            Eq(RootAccess.Read, pvm.Root!.Access, "a folder is added read-only");
            Eq(vm.T("projects.readonly"), S69Text(page, ProjectsPage.Names.ReadOnlyMark), "the page says 唯讀");
            Eq("pin_here,ReadOnly", S628Rail(page), "a read-only folder: no 新資料夾, and it says why");
            S610SelectFiles(page, "a.txt");
            foreach (var name in new[] { "new_folder", "rename", "cut", "paste", "delete", "grant" })
                True(!S621Has(page, EN.Action(name)), name + " is not there in a read-only folder");
            True(!Named<Button>(page, ProjectsPage.Names.MakeReadOnly).IsVisible, "改回唯讀 is not shown");
            S69Click(page, ProjectsPage.Names.MakeWritable);
            True(Named<Control>(page, ProjectsPage.Names.ConfirmPanel).IsVisible, "改成可以寫入 asks first");
            Eq(RootAccess.Read, pvm.Root!.Access, "nothing changed yet");
            S69Click(page, ProjectsPage.Names.CancelWritable);
            True(!Named<Control>(page, ProjectsPage.Names.ConfirmPanel).IsVisible, "先不要 closes it");
            Eq(RootAccess.Read, pvm.Root!.Access, "still read-only");
            S69Click(page, ProjectsPage.Names.MakeWritable);
            S69Click(page, ProjectsPage.Names.ConfirmWritable);
            Eq(RootAccess.ReadWrite, pvm.Root!.Access, "writable after 確定可以寫入");
            Eq(vm.T("projects.writable.mark"), S69Text(page, ProjectsPage.Names.ReadOnlyMark), "the page says 可以寫入");
            Eq(vm.T("projects.done.writable"), S69Text(page, ProjectsPage.Names.Message), "and says so");
            S610SelectFiles(page);
            True(S621Has(page, EN.Action("new_folder")), "新資料夾 is on in a writable folder");
            S610SelectFiles(page, "a.txt");
            foreach (var name in new[] { "rename", "cut", "delete" })
                True(S621Has(page, EN.Action(name)), name + " is on in a writable folder");
            Eq("root_access", pvm.Operations[0].Action, "recorded in 最近的檔案操作");
            True(Named<ListBox>(page, ProjectsPage.Names.Operations).ItemCount == 1, "the record is shown");
            S69Click(page, ProjectsPage.Names.MakeReadOnly);
            Eq(RootAccess.Read, pvm.Root!.Access, "改回唯讀 needs no confirmation");
            Eq(RootAccess.Read, seed.Reg.ListRoots(S69Me, pvm.Project!.Id).Value.Single().Access, "stored");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    // ------------------------------------------------------------------ T324 新資料夾 (X3, X4 A)

    private static void T324NewFolder()
    {
        string leaf = NewDir("s610-leaf"), folder = NewDir("s610-files");
        var (window, vm, page, pvm, seed, _) = S610Open(leaf, folder, writable: true);
        try
        {
            S628Act(page, "new_folder");
            True(Directory.Exists(Path.Combine(folder, "新資料夾")), "made on disk");
            S628Name(page, "第一章");
            True(Directory.Exists(Path.Combine(folder, "第一章")), "with the name typed");
            Eq(string.Format(CultureInfo.CurrentCulture, vm.T("explorer.done.renamed"), "第一章"), S628Said(page), "the page says so");
            Eq("第一章", S610Names(pvm), "listed at once");
            foreach (var (name, code) in new[] { ("第一章", "file_exists"), ("CON", "name_invalid"), ("a?b", "name_invalid") })
            {
                S610SelectFiles(page);
                S628Act(page, "new_folder");
                S628Name(page, name);
                Eq(vm.T("explorer.code." + code), S628Said(page), name + ": not used, in the page's words");
                Directory.Delete(Path.Combine(folder, "新資料夾"));
                Eq("第一章", S623Names(folder), "only the one folder");
                S628Click(page, EN.Refresh);
            }
            S628Open(page, "第一章");
            S628Act(page, "new_folder");
            S628Name(page, "內頁");
            True(Directory.Exists(Path.Combine(folder, "第一章", "內頁")), "made in the folder that is open");
            Eq("rename,mkdir", string.Join(",", pvm.Operations.Take(2).Select(o => o.Action)), "recorded");
            Eq(("第一章\\新資料夾", "第一章\\內頁"), (pvm.Operations[1].Path, pvm.Operations[0].TargetPath), "with its path");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    // ------------------------------------------------------------------ T325 改檔名; a source is refused (X5 A)

    private static void T325RenameFile()
    {
        string leaf = NewDir("s610-leaf"), folder = NewDir("s610-files");
        File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
        File.WriteAllText(Path.Combine(folder, "s.pdf"), "%PDF-1.4 s");
        var (window, vm, page, pvm, seed, _) = S610Open(leaf, folder, writable: true);
        try
        {
            S610SelectFiles(page, "a.txt");
            S628Act(page, "rename");
            S628Name(page, "b.txt");
            True(File.Exists(Path.Combine(folder, "b.txt")) && !File.Exists(Path.Combine(folder, "a.txt")), "renamed on disk");
            Eq(string.Format(CultureInfo.CurrentCulture, vm.T("explorer.done.renamed"), "b.txt"), S628Said(page), "the page says so");
            Eq("b.txt,s.pdf", S610Names(pvm), "listed again");
            S610SelectFiles(page, "s.pdf");
            S628Act(page, "source");
            S628Act(page, "rename");
            S628Name(page, "t.pdf");
            Eq(vm.T("explorer.code.source_in_use"), S628Said(page), "a source is not renamed, and the page says why");
            True(File.Exists(Path.Combine(folder, "s.pdf")), "still there");
            S610SelectFiles(page, "b.txt", "s.pdf");
            True(!S621Has(page, EN.Action("rename")), "改名 is for one item only");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    // ------------------------------------------------------------------ T326 複製到… (X3, X4 A)

    private static void T326CopyTo()
    {
        string leaf = NewDir("s610-leaf"), folder = NewDir("s610-files");
        File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
        File.WriteAllText(Path.Combine(folder, "b.txt"), "bb");
        Directory.CreateDirectory(Path.Combine(folder, "out"));
        var (window, vm, page, pvm, seed, _) = S610Open(leaf, folder, writable: true);
        try
        {
            S610SelectFiles(page, "a.txt", "b.txt");
            S628Act(page, "copy");
            S628Open(page, "out");
            Eq(0, Directory.GetFiles(Path.Combine(folder, "out")).Length, "複製 alone writes nothing");
            S628Act(page, "paste");
            Eq("a", File.ReadAllText(Path.Combine(folder, "out", "a.txt")), "a copied");
            Eq("bb", File.ReadAllText(Path.Combine(folder, "out", "b.txt")), "b copied");
            True(File.Exists(Path.Combine(folder, "a.txt")) && File.Exists(Path.Combine(folder, "b.txt")), "the originals stay");
            Eq(string.Format(CultureInfo.CurrentCulture, vm.T("explorer.done.copy"), 2), S628Said(page), "已複製 2 個");
            Eq(2, pvm.Operations.Count(o => o.Action == "copy" && o.Result == "ok"), "both recorded");
            True(pvm.Operations.All(o => o.Action != "copy" || string.Equals(o.Sha256, Sha(Path.Combine(folder, "out", Path.GetFileName(o.TargetPath!))), StringComparison.OrdinalIgnoreCase)), "with their SHA-256");
            Eq("a.txt,b.txt", S610Names(pvm), "listed at once, nothing more copied");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    // ------------------------------------------------------------------ T327 the same name there: 跳過 or 保留兩個 (X3 A)

    private static void T327Conflict()
    {
        string leaf = NewDir("s610-leaf"), folder = NewDir("s610-files");
        File.WriteAllText(Path.Combine(folder, "a.txt"), "new a");
        File.WriteAllText(Path.Combine(folder, "c.txt"), "c");
        Directory.CreateDirectory(Path.Combine(folder, "out"));
        File.WriteAllText(Path.Combine(folder, "out", "a.txt"), "old a");
        var bin = new S621Bin(NewDir("s610-bin"));
        var (window, vm, page, pvm, seed, _) = S610Open(leaf, folder, writable: true, bin: bin);
        try
        {
            void Paste(params string[] names)
            {
                if (pvm.Files.Folder != folder) S628Open(page, "..");
                S610SelectFiles(page, names);
                S628Act(page, "copy");
                S628Open(page, "out");
                S628Act(page, "paste");
            }
            string Out(string name) => File.ReadAllText(Path.Combine(folder, "out", name));
            Paste("a.txt", "c.txt");
            True(S621Has(page, EN.AskPanel) && S621Has(page, EN.Action("skip")) && S621Has(page, EN.Action("keep_both")), "asks");
            Eq("a.txt", string.Join(",", pvm.Files.AskingConflict!.Items.Select(i => i.Name)), "for the one item");
            Eq("c", Out("c.txt"), "the other item was copied already");
            Eq("old a", Out("a.txt"), "nothing overwritten");
            S628Act(page, "skip");
            True(!S621Has(page, EN.AskPanel), "略過 closes it");
            Eq("old a", Out("a.txt"), "skipped");
            Eq("skipped", pvm.Operations[0].Result, "recorded as skipped");

            Paste("a.txt");
            S628Act(page, "keep_both");
            Eq(("new a", "old a"), (Out("a (2).txt"), Out("a.txt")), "保留兩者 adds (2), the old one is kept");

            Paste("a.txt");
            S628Act(page, "conflict_cancel");
            True(!S621Has(page, EN.AskPanel) && bin.Recycled.Count == 0, "取消");
            Eq("a (2).txt,a.txt,c.txt", S623Names(Path.Combine(folder, "out")), "nothing more");

            Paste("a.txt");
            S628Act(page, "replace");
            Eq(("new a", Path.Combine(folder, "out", "a.txt")), (Out("a.txt"), bin.Recycled.Single()), "取代: the old one is in the 資源回收筒");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    // ------------------------------------------------------------------ T328 搬移到… (X3, X5 A)

    private static void T328MoveTo()
    {
        string leaf = NewDir("s610-leaf"), folder = NewDir("s610-files");
        File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
        File.WriteAllText(Path.Combine(folder, "b.txt"), "b");
        File.WriteAllText(Path.Combine(folder, "s.pdf"), "%PDF-1.4 s");
        Directory.CreateDirectory(Path.Combine(folder, "to"));
        var (window, vm, page, pvm, seed, _) = S610Open(leaf, folder, writable: true);
        try
        {
            S610SelectFiles(page, "s.pdf");
            S628Act(page, "source");
            S610SelectFiles(page, "a.txt", "b.txt", "s.pdf");
            S628Act(page, "cut");
            S628Open(page, "to");
            S628Act(page, "paste");
            True(File.Exists(Path.Combine(folder, "to", "a.txt")) && File.Exists(Path.Combine(folder, "to", "b.txt")), "two moved");
            True(!File.Exists(Path.Combine(folder, "a.txt")) && !File.Exists(Path.Combine(folder, "b.txt")), "not copied: moved");
            True(File.Exists(Path.Combine(folder, "s.pdf")) && !File.Exists(Path.Combine(folder, "to", "s.pdf")), "the source stayed");
            string message = S628Said(page);
            True(message.StartsWith(string.Format(CultureInfo.CurrentCulture, vm.T("explorer.done.moved"), 2), StringComparison.Ordinal)
                 && message.Contains("1 個沒有完成", StringComparison.Ordinal) && message.Contains(vm.T("explorer.code.source_in_use"), StringComparison.Ordinal), "two done, one not, and why: " + message);
            S628Open(page, "..");
            Eq("s.pdf,to", string.Join(",", pvm.Listing!.Entries.Select(e => e.Name).Order(StringComparer.Ordinal)), "listed again");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    // ------------------------------------------------------------------ T329 changed outside Leaf: listed again by itself (X4 A)

    private static void T329Watch()
    {
        string leaf = NewDir("s610-leaf"), folder = NewDir("s610-files");
        File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
        var (window, vm, page, pvm, seed, _) = S610Open(leaf, folder, writable: true);
        try
        {
            var files = pvm.Files;
            int listed = 0;
            files.Listed += () => listed++;
            True(files.Watching && files.Folder == folder, "the open folder is watched");
            File.WriteAllText(Path.Combine(folder, "outside.txt"), "made by another program");
            Pump(() => files.Items.Any(e => e.Name == "outside.txt") && pvm.Listing!.Entries.Any(e => e.Name == "outside.txt"), 10);
            True(listed > 0, "listed again because the folder changed");
            S610SelectFiles(page, "a.txt");
            File.AppendAllText(Path.Combine(folder, "a.txt"), " changed outside");
            Pump(() => files.Items.Any(e => e.Name == "a.txt" && e.Length > 1) && files.Selected is [{ Length: > 1 }], 10);   // the new size; still selected, as it is now
            S628Settle(page);
            vm.Navigate(ShellViewModel.Home);
            Pump(() => view(window) is not ProjectsPage);
            True(!files.Watching, "leaving the page stops watching at once");
            listed = 0;
            File.WriteAllText(Path.Combine(folder, "while-away.txt"), "x");
            var until = DateTime.UtcNow.AddSeconds(1.5);          // three times the explorer's delay
            while (DateTime.UtcNow < until) Pump(() => true);
            Eq((0, false), (listed, files.Watching), "nothing read while away");
            vm.Navigate(ShellViewModel.ProjectsKey);
            Pump(() => files.Watching && !pvm.Busy, 10);
            True(files.Folder == folder && files.Items.Any(e => e.Name == "while-away.txt"), "watching again on return, and up to date");
            static Control? view(Window w) => Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(w).OfType<ShellView>().Single().CurrentPage;
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    // ------------------------------------------------------------------ T330 預覽 (X6 A)

    private static void T330Preview()
    {
        string leaf = NewDir("s610-leaf"), folder = NewDir("s610-files");
        File.WriteAllText(Path.Combine(folder, "note.md"), "# 標題\n內容");
        File.WriteAllBytes(Path.Combine(folder, "big5.txt"), [0xA4, 0xA4, 0xA4, 0xE5]);
        File.WriteAllText(Path.Combine(folder, "doc.pdf"), "%PDF-1.4");
        var bitmap = new Avalonia.Media.Imaging.WriteableBitmap(new Avalonia.PixelSize(1200, 600), new Avalonia.Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888,
            Avalonia.Platform.AlphaFormat.Premul);
#pragma warning disable CS0618   // the PNG encoder's older overload: only to make a test image
        bitmap.Save(Path.Combine(folder, "wide.png"));
#pragma warning restore CS0618
        var opened = new List<string>();
        var (window, vm, page, pvm, seed, _) = S610Open(leaf, folder, writable: false, opened.Add);
        try
        {
            S628Settle(page);
            string Info() => S69Text(page, EN.PreviewInfo);
            Eq(vm.T("explorer.preview.none"), Info(), "nothing chosen");
            S610SelectFiles(page, "note.md");
            Eq("# 標題\n內容", S69Text(page, EN.PreviewText), "the text is shown");
            True(Named<TextBlock>(page, EN.PreviewText).IsVisible && !Named<Image>(page, EN.PreviewImage).IsVisible, "as text");
            S610SelectFiles(page, "wide.png");
            var image = Named<Image>(page, EN.PreviewImage);
            True(image.IsVisible && image.Source is Avalonia.Media.Imaging.Bitmap, "the image is shown");
            Eq(ProjectsViewModel.PreviewWidth, pvm.Files.Preview!.Picture!.PixelSize.Width, "scaled to 512 px wide");
            Eq(256, pvm.Files.Preview.Picture.PixelSize.Height, "keeping its shape");
            S610SelectFiles(page, "big5.txt");
            True(Info().Contains(vm.T("projects.preview.reason.not_utf8"), StringComparison.Ordinal), "無法預覽");
            S610SelectFiles(page, "doc.pdf");
            Eq("pdf", pvm.Files.Preview!.Kind, "a PDF: its first page, as in the files view");
            True(Info().StartsWith("doc.pdf", StringComparison.Ordinal), "name, size and time");
            S628Act(page, "open");
            S683eInBench(vm, Path.Combine(folder, "doc.pdf"), opened, ShellViewModel.ProjectsKey);          // S6.83e (Q1 A): in the 工作台, not Windows
            S610SelectFiles(page, "doc.pdf", "note.md");
            Eq((string.Format(CultureInfo.CurrentCulture, vm.T("explorer.preview.many"), 2), false), (Info(), image.IsVisible), "two chosen: no preview");
            Eq(0, pvm.Operations.Count, "previewing records nothing");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    // ------------------------------------------------------------------ T331 搜尋 (X7 A)

    private static void T331Search()
    {
        string leaf = NewDir("s610-leaf"), folder = NewDir("s610-files");
        var (window, vm, page, pvm, seed, p) = S610Open(leaf, folder, writable: false);
        try
        {
            for (int i = 0; i < 22; i++) seed.Text(p.Id, "葉脈-" + i.ToString("D2", CultureInfo.InvariantCulture) + ".txt", "x");
            var notes = NoteStore.Create(seed.Reg, seed.Art, seed.Tasks).Value;
            notes.CreateNote(S69Me, p.Id, "葉脈筆記", Lifecycle.Pinned, new BlockDocument([]));
            S610Type(page, ProjectsPage.Names.SearchBox, "葉脈");
            S69Click(page, ProjectsPage.Names.SearchGo);
            Eq(23, pvm.SearchResults!.Total, "23 hits in P");
            Eq(20, Named<ListBox>(page, ProjectsPage.Names.SearchResults).ItemCount, "20 a page");
            Eq(string.Format(CultureInfo.InvariantCulture, vm.T("projects.search.count"), 23, 1, 20), S69Text(page, ProjectsPage.Names.SearchCount), "how many");
            S69Click(page, ProjectsPage.Names.SearchMore);
            Eq(3, Named<ListBox>(page, ProjectsPage.Names.SearchResults).ItemCount, "the next page");
            True(!Named<Button>(page, ProjectsPage.Names.SearchMore).IsEffectivelyEnabled, "no page after it");
            S610Type(page, ProjectsPage.Names.SearchBox, "葉脈筆記");
            Key(Named<TextBox>(page, ProjectsPage.Names.SearchBox), Avalonia.Input.Key.Enter);
            Pump(() => !pvm.Busy);
            Pump(() => !pvm.Busy);
            Eq(1, pvm.SearchResults!.Total, "Enter searches too");
            S69Select(page, ProjectsPage.Names.SearchResults, 0);
            Eq(2, pvm.Tab, "a note hit opens 筆記");
            True(Named<RadioButton>(page, ProjectsPage.Names.TabNotes).IsChecked == true, "the tab is shown");
            Eq(0, Named<ListBox>(page, ProjectsPage.Names.Notes).SelectedIndex, "and the note is selected");
            S610Type(page, ProjectsPage.Names.SearchBox, "葉脈-07");
            S69Click(page, ProjectsPage.Names.SearchGo);
            S69Select(page, ProjectsPage.Names.SearchResults, 0);
            Eq(1, pvm.Tab, "an artifact hit opens 來源和成果");
            True(Named<ListBox>(page, ProjectsPage.Names.Sources).SelectedIndex >= 0, "and the artifact is selected");
            S69Click(page, ProjectsPage.Names.SearchClear);
            True(!Named<Control>(page, ProjectsPage.Names.SearchCount).IsEffectivelyVisible, "清除搜尋 hides the results");
            S610Type(page, ProjectsPage.Names.SearchBox, "\"unclosed");
            S69Click(page, ProjectsPage.Names.SearchGo);
            Eq(vm.T("projects.error.search_query_invalid"), S69Text(page, ProjectsPage.Names.Message), "a bad query in the page's words");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    // ------------------------------------------------------------------ T332 the workspace session (X8 A)

    private static void T332Session()
    {
        string leaf = NewDir("s610-leaf"), folder = NewDir("s610-files");
        Directory.CreateDirectory(Path.Combine(folder, "sub"));
        File.WriteAllText(Path.Combine(folder, "sub", "x.txt"), "x");
        string session = Path.Combine(leaf, "session", "workspace.json");
        ProjectId pid;
        var (window, vm, page, pvm, seed, p) = S610Open(leaf, folder, writable: false);
        try
        {
            pid = p.Id;
            S628Open(page, "sub");
            Eq("sub", pvm.Listing!.RelativePath, "in the subfolder");
            Named<CheckBox>(page, ProjectsPage.Names.ShowArchived).IsChecked = true;
            Pump(() => !pvm.Busy);
            Named<RadioButton>(page, ProjectsPage.Names.TabNotes).IsChecked = true;
            Pump(() => File.Exists(session) && File.ReadAllText(session).Contains("\"tab\":2", StringComparison.Ordinal), 10);
        }
        finally { Close(window, vm); seed.Dispose(); }
        var saved = JsonNode.Parse(File.ReadAllText(session))!.AsObject();
        Eq("leaf.workspace-session/1", (string?)saved["schema"], "its schema");
        Eq(LeafIds.Format(pid), (string?)saved["project"], "the project");
        Eq("sub", (string?)saved["folder"], "the folder");
        Eq(true, (bool?)saved["show_archived"], "顯示封存的");
        True(!File.Exists(session + ".tmp"), "no temporary file left");

        var (window2, vm2, view2) = OpenS69(leaf);
        try
        {
            var (page2, pvm2) = ShowProjects(vm2, view2);
            Pump(() => pvm2.Project is not null && pvm2.Listing is not null && !pvm2.Busy, 10);
            Eq(pid, pvm2.Project!.Id, "the project is selected again");
            Eq(2, pvm2.Tab, "the tab");
            Eq("sub", pvm2.Listing!.RelativePath, "the folder");
            Pump(() => pvm2.Files is { Loading: false, Folder: not null });
            Eq(Path.Combine(folder, "sub"), pvm2.Files.Folder, "also in the 檔案 tab");
            True(pvm2.ShowArchived && Named<CheckBox>(page2, ProjectsPage.Names.ShowArchived).IsChecked == true, "顯示封存的");
        }
        finally { Close(window2, vm2); }

        // a project that is gone, or a broken file: ignored, the page starts from the top
        File.WriteAllText(session, "{\"schema\":\"leaf.workspace-session/1\",\"project\":\"" + LeafIds.Format(LeafIds.New<ProjectId>()) + "\",\"tab\":2}");
        var (window3, vm3, view3) = OpenS69(leaf);
        try
        {
            var (_, pvm3) = ShowProjects(vm3, view3);
            Pump(() => !pvm3.Busy);
            True(pvm3.Project is null && pvm3.Tab == 0, "an unknown project is ignored");
        }
        finally { Close(window3, vm3); }
        File.WriteAllText(session, "{ not json");
        var (window4, vm4, view4) = OpenS69(leaf);
        try
        {
            var (_, pvm4) = ShowProjects(vm4, view4);
            Pump(() => !pvm4.Busy);
            True(pvm4.IsOpen && pvm4.Error is null && pvm4.Project is null, "a broken file is ignored");
        }
        finally { Close(window4, vm4); }
    }
}
