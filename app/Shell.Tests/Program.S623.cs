extern alias leafcore;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Platform.Storage;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Explorer;
using DuplexScanPDF.Shell.UI.Projects;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Registry;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.23 T428-T433 (spec _handoff/S6_23_EXPLORER_LINKS_SPEC_zh_TW.md H1-H5 A): the 檔案總管 with the projects,
/// the clipboard and drags from Windows. The clipboard is a pretend one: the person's own is never touched.</summary>
internal static partial class Program
{
    private sealed class S623Clipboard : IFileClipboard
    {
        private ClipboardFiles? _now;
        private uint _sequence;
        public bool Busy { get; set; }
        public ClipboardFiles? Now => _now;
        public IntPtr Owner { get; set; }
        public bool HasFiles => _now is not null;
        public ClipboardFiles? Read() => _now;

        public Task<bool> Set(IReadOnlyList<string> paths, string marker)
        {
            if (!Busy) _now = new ClipboardFiles(paths, false, marker, ++_sequence);
            return Task.FromResult(!Busy);
        }

        public Task Clear(uint sequence)
        {
            if (sequence == _sequence) Text();
            return Task.CompletedTask;
        }

        /// <summary>Another program copied or cut files.</summary>
        public void Windows(bool cut, params string[] paths) => _now = new ClipboardFiles(paths, cut, null, ++_sequence);

        /// <summary>Another program copied text.</summary>
        public void Text()
        {
            _now = null;
            _sequence++;
        }
    }

    private static (S621World W, S623Clipboard Clip, ExplorerViewModel Vm) S623Vm(string name)
    {
        var w = S621Make(name);
        var clip = new S623Clipboard();
        return (w, clip, new ExplorerViewModel(k => ShellText.Get(ShellText.Zh, k),
            new ExplorerServices { DataFolder = w.Data, Places = w.Places, RecycleBin = w.Bin, Clipboard = clip }));
    }

    private static void S623Do(ExplorerViewModel vm, Task t) => Pump(() => t.IsCompleted && vm.Working == 0 && !vm.Loading, 60);

    private static void S623Pick(ExplorerViewModel vm, params string[] names)
    {
        vm.Select(vm.Items.Where(i => names.Contains(i.Name)));
        Eq(names.Length, vm.Selected.Count, "selected " + string.Join(",", names));
        Pump(() => true);
    }

    private static string S623Names(string folder) => string.Join(",", Directory.GetFileSystemEntries(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));

    private static IReadOnlyList<leafcore::Leaf.Artifacts.SourceInfo> S623Sources(string leaf, ProjectId p)
    {
        using var s = WorkspaceService.Open(leaf, NewDir("s623-temp")).Value;
        return s.Content(p).Value.Sources.Select(r => r.Source).ToList();
    }

    /// <summary>The shell's 檔案總管, after the projects were read.</summary>
    private static (ExplorerPage Page, ExplorerViewModel Vm) S623Explorer(Window window, ShellViewModel vm)
    {
        vm.Navigate(ShellViewModel.ExplorerKey);
        Pump(() => vm.Explorer is { Loading: false, Working: 0 } e && e.ProjectFolders.Count > 0, 60);
        return (Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<ExplorerPage>().Single(), vm.Explorer!);
    }

    /// <summary>T428 (H1 A): files already in a project folder. Asked once, with what it means; 取消 registers nothing;
    /// the file stays as it was and then cannot be removed here. Also in a folder the project only reads. Folders and
    /// programs are left out and counted; more than 50 files are refused.</summary>
    private static void T428SourceInside()
    {
        string leaf = NewDir("s623-leaf"), files = NewDir("s623-files");
        S621Write(Path.Combine(files, "sub", "a.txt"), "aaa");
        S621Write(Path.Combine(files, "sub", "b.txt"), "bbb");
        S621Write(Path.Combine(files, "sub", "run.exe"), "MZ");
        Directory.CreateDirectory(Path.Combine(files, "sub", "deep"));
        for (int i = 0; i < 51; i++) S621Write(Path.Combine(files, "many", i + ".txt"));
        var (window, vm, _, _, seed, p) = S610Open(leaf, files, writable: false);
        try
        {
            var (page, ex) = S623Explorer(window, vm);
            Pump(() => ex.IsHome && ex.Items.Count == ex.Quick.Pinned.Count(Directory.Exists), 10);          // 快速存取 is filled on the first visit
            S621Go(ex, Path.Combine(files, "sub"));
            S623Pick(ex, "run.exe", "deep");
            True(!S621Has(page, ExplorerPage.Names.Action("source")), "nothing here can be a source: no button");
            ex.SelectAll();
            Pump(() => true);
            S621Click(page, ExplorerPage.Names.Action("source"));
            Pump(() => ex.AskingSource is not null && ex.Working == 0);
            True(ex.AskingSource is { Inside: true, Left: 2, Items.Count: 2 }, "two files, two left out");
            True(page.GetText().Contains("之後可以取消登記", StringComparison.Ordinal), "what it means, in words");
            S621Click(page, ExplorerPage.Names.Action("source_no"));
            Eq(0, S623Sources(leaf, p.Id).Count, "取消: nothing registered");
            S621Click(page, ExplorerPage.Names.Action("source"));
            Pump(() => ex.AskingSource is not null && ex.Working == 0);
            S621Click(page, ExplorerPage.Names.Action("source_yes"));
            Pump(() => ex.Working == 0 && ex.Message.Contains("已登記 2", StringComparison.Ordinal));
            Eq(@"sub\a.txt,sub\b.txt", string.Join(",", S623Sources(leaf, p.Id).Select(s => s.RelativePath.Replace('/', '\\')).Order(StringComparer.Ordinal)), "both registered");
            Eq("a.txt,b.txt,deep,run.exe", S623Names(Path.Combine(files, "sub")), "nothing copied or moved");
            string broken = NewDir("s623-broken");
            S621Write(Path.Combine(broken, "catalog", "leaf.sqlite"), "not a database");
            using (var bad = new ExplorerProjects(broken, NewDir("s623-temp")))
                True(bad.InUse(files), "a catalog that cannot be read: everything counts as a source");
            using (var none = new ExplorerProjects(NewDir("s623-none"), NewDir("s623-temp")))
                True(!none.InUse(files), "no catalog: nothing does");
            ex.Grants.Add(files);
            Eq(ExplorerCodes.SourceInUse, ex.Ops.Delete([S621Item(Path.Combine(files, "sub", "a.txt"))])[0].Code, "a source cannot be removed here");

            S621Go(ex, Path.Combine(files, "many"));
            ex.SelectAll();
            S623Do(ex, ex.AskSource());
            True(ex.AskingSource is null && ex.MessageIsError && ex.Message.Contains("50", StringComparison.Ordinal), "51 files are too many");
        }
        finally
        {
            Close(window, vm);
            seed.Dispose();
        }
    }

    /// <summary>T429 (H1 A): a file outside the projects is copied into a writable project folder and the copy is
    /// registered, the original stays; a name that is taken asks first, and 略過 registers nothing; a project without a
    /// writable folder says so and leads to the 專案 page.</summary>
    private static void T429SourceOutside()
    {
        string leaf = NewDir("s623-leaf"), files = NewDir("s623-files"), other = NewDir("s623-other");
        S621Write(Path.Combine(other, "a.txt"), "mine");
        S621Write(Path.Combine(other, "b.txt"), "new");
        S621Write(Path.Combine(files, "b.txt"), "old");
        var (window, vm, _, pvm, seed, p) = S610Open(leaf, files, writable: true);
        try
        {
            var q = seed.Reg.CreateProject(S69Me, p.WorkspaceId, null, "Empty").Value;
            var (page, ex) = S623Explorer(window, vm);
            S621Go(ex, other);
            S623Pick(ex, "a.txt", "b.txt");
            S621Click(page, ExplorerPage.Names.Action("source"));
            Pump(() => ex.AskingSource is not null && ex.Working == 0);
            True(ex.AskingSource is { Inside: false } ask && ask.Project.Id == p.Id.Value && ask.Folder!.Path == files, "the project that can take them comes first");
            True(S621Has(page, ExplorerPage.Names.SourceProject) && S621Has(page, ExplorerPage.Names.SourceFolder), "project and folder to choose");
            S621Click(page, ExplorerPage.Names.Action("source_yes"));
            Pump(() => ex.AskingConflict is not null && ex.Working == 0 && !ex.Loading);
            Eq("a.txt", string.Join(",", S623Sources(leaf, p.Id).Select(s => s.RelativePath)), "a.txt copied and registered, b.txt asks");
            S621Click(page, ExplorerPage.Names.Action("skip"));
            Pump(() => ex.AskingConflict is null && ex.Working == 0 && !ex.Loading);
            Eq(1, S623Sources(leaf, p.Id).Count, "略過 registers nothing");
            S623Pick(ex, "b.txt");
            S623Do(ex, ex.AskSource());
            S623Do(ex, ex.ConfirmSource(true));
            S623Do(ex, ex.ResolveConflict(ExplorerConflict.KeepBoth));
            Eq("a.txt,b (2).txt", string.Join(",", S623Sources(leaf, p.Id).Select(s => s.RelativePath).Order(StringComparer.Ordinal)), "保留兩者 registers the new copy");
            Eq("old", File.ReadAllText(Path.Combine(files, "b.txt")), "the one there is untouched");
            Eq("a.txt,b.txt", S623Names(other), "the originals stay");

            S623Do(ex, ex.AskSource());
            var box = Named<ComboBox>(page, ExplorerPage.Names.SourceProject);
            box.SelectedIndex = ex.AskingSource!.Projects.ToList().FindIndex(x => x.Id == q.Id.Value);
            Pump(() => ex.AskingSource is { Folder: null });
            True(!S621Has(page, ExplorerPage.Names.Action("source_yes")), "no writable folder: nothing to confirm");
            S621Click(page, ExplorerPage.Names.Action("source_project"));
            Pump(() => vm.CurrentKey == ShellViewModel.ProjectsKey && !pvm.Busy && pvm.Project?.Id == q.Id, 60);
            Eq(0, pvm.Tab, "the 專案 page on that project's 檔案");
        }
        finally
        {
            Close(window, vm);
            seed.Dispose();
        }
    }

    /// <summary>T430 (H2 A): a search hit opens the 專案 page on its project: a source selected, a note opened. With
    /// unsaved changes in another note it asks first: 取消 stays there, 放棄 goes on. Back in the 檔案總管 the folder, the
    /// search and the hits are still there.</summary>
    private static void T430HitJump()
    {
        var w = S611Open();
        try
        {
            string files = w.Pvm.Content!.Roots[0].Path;
            S621Write(Path.Combine(files, "sub", "kiwifruit.txt"), "x");
            True(seed(w).RegisterSource(S69Me, w.P.Id, w.Pvm.Content.Roots[0].Id, @"sub\kiwifruit.txt", "text/plain").Ok, "a source");
            var kiwi = S611New(w, "kiwifruit note");
            S611New(w, "other note");
            var (page, ex) = S623Explorer(w.Window, w.Vm);
            string sub = Path.Combine(files, "sub");
            S621Go(ex, sub);
            Named<TextBox>(page, ExplorerPage.Names.SearchBox).Text = "kiwifruit";
            Pump(() => ex.Search == "kiwifruit");
            S623Do(ex, ex.SearchProject());
            Eq("note,source", string.Join(",", ex.Hits.Select(h => h.Kind).Order(StringComparer.Ordinal)), "both are found");
            Pump(() => true);

            // a real click on the source's row
            var list = Named<ListBox>(page, ExplorerPage.Names.Hits);
            var row = list.ContainerFromIndex(ex.Hits.ToList().FindIndex(h => h.Kind == "source"))!;
            var at = row.TranslatePoint(new Point(30, 10), w.Window)!.Value;
            w.Window.MouseDown(at, MouseButton.Left);
            w.Window.MouseUp(at, MouseButton.Left);
            Pump(() => w.Vm.CurrentKey == ShellViewModel.ProjectsKey && !w.Pvm.Busy && w.Pvm.Tab == 1 && w.Pvm.Highlight is null, 60);
            True(Named<ListBox>(w.Window, ProjectsPage.Names.Sources).SelectedIndex >= 0, "the source is selected");

            (page, ex) = S623Explorer(w.Window, w.Vm);
            for (int i = 0; i < 5; i++) Pump(() => !ex.Loading);
            Eq(sub, ex.Folder, "still in the folder");
            Eq("kiwifruit", Named<TextBox>(page, ExplorerPage.Names.SearchBox).Text, "the search is still there");
            Eq(2, ex.Hits.Count, "and the hits");

            void Jump()
            {
                S623Explorer(w.Window, w.Vm).Vm.OpenHit(ex.Hits.Single(h => h.Kind == "note"));
                Pump(() => w.Vm.CurrentKey == ShellViewModel.ProjectsKey && !w.Pvm.Busy && (w.Pvm.Ask == NoteAsk.Unsaved || w.Pvm.OpenNote?.Id == kiwi.Id), 60);
            }
            w.Pvm.AddBlock(-1, "paragraph");
            True(w.Pvm.NoteDirty, "the other note has changes");
            Jump();
            True(w.Pvm.Ask == NoteAsk.Unsaved && w.Pvm.Tab == 2 && w.Pvm.OpenNote!.Title == "other note", "asked first, where it can be answered");
            var stay = w.Pvm.AnswerUnsaved(2);
            Pump(() => stay.IsCompleted);
            True(w.Pvm.NoteDirty && w.Pvm.OpenNote!.Title == "other note", "取消: still there, nothing lost");
            Jump();
            var go = w.Pvm.AnswerUnsaved(1);
            Pump(() => go.IsCompleted && !w.Pvm.Busy, 60);
            Eq(kiwi.Id, w.Pvm.OpenNote!.Id, "放棄: the note is open");
        }
        finally { S611Close(w); }

        static leafcore::Leaf.Artifacts.ArtifactStore seed(S611World w) => w.Seed.Art;
    }

    /// <summary>T431 (H3 A): 複製 and 剪下 here put the files on the clipboard, both as a copy for Windows, with Leaf
    /// Studio's marker; a paste here of what was cut here still moves and empties the clipboard; what was copied last
    /// wins; text copied since means nothing to paste; a busy clipboard is said. The DROPFILES block is laid out as
    /// Windows wants it.</summary>
    private static void T431ClipboardOut()
    {
        byte[] block = WindowsFileClipboard.DropFiles([@"C:\a", @"C:\中"]);
        Eq(20, BitConverter.ToInt32(block, 0), "the list starts after the head");
        Eq(1, BitConverter.ToInt32(block, 16), "Unicode");
        Eq("C:\\a\0C:\\中\0\0", System.Text.Encoding.Unicode.GetString(block, 20, block.Length - 20), "zero after each path, one more at the end");

        var (w, clip, vm) = S623Vm("s623-out");
        string a = Path.Combine(w.Free, "a"), b = Path.Combine(w.Free, "b");
        S621Write(Path.Combine(a, "1.txt"));
        S621Write(Path.Combine(a, "2.txt"));
        Directory.CreateDirectory(b);
        vm.Grants.Add(w.Free);
        S621Go(vm, a);
        True(!vm.CanPaste, "nothing to paste yet");
        S623Pick(vm, "1.txt");
        vm.Cut();
        True(clip.Now is { Cut: false, Marker: not null } && clip.Now.Paths.Single() == Path.Combine(a, "1.txt"), "Windows sees a copy, never a cut");
        S621Go(vm, b);
        S623Do(vm, vm.Paste());
        True(S623Names(a) == "2.txt" && S623Names(b) == "1.txt", "here it is moved");
        True(!clip.HasFiles && !vm.CanPaste, "and used up, on the clipboard too");
        S621Go(vm, b);
        S623Pick(vm, "1.txt");
        vm.Cut();
        S621Go(vm, a);
        Task first = vm.Paste(), second = vm.Paste();
        S623Do(vm, Task.WhenAll(first, second));
        True(S623Names(a) == "1.txt,2.txt" && S623Names(b) == "" && vm.AskingConflict is null, "貼上 pressed twice: moved once, no second copy");
        File.Move(Path.Combine(a, "1.txt"), Path.Combine(b, "1.txt"));

        S621Go(vm, a);
        S623Pick(vm, "2.txt");
        vm.Cut();
        string win = Path.Combine(w.Root, "elsewhere", "w.txt");
        S621Write(win);
        clip.Windows(false, win);
        S621Go(vm, b);
        S623Do(vm, vm.Paste());
        True(S623Names(b) == "1.txt,w.txt" && S623Names(a) == "2.txt", "copied in Windows later: that one is pasted, the cut is not done");
        S621Go(vm, a);
        S623Pick(vm, "2.txt");
        vm.Cut();
        clip.Text();
        S621Go(vm, b);
        S623Do(vm, vm.Paste());
        Eq("2.txt", S623Names(a), "text copied later: nothing is moved");
        S621Go(vm, a);
        S623Pick(vm, "2.txt");
        clip.Busy = true;
        vm.Copy();
        True(vm.MessageIsError && !vm.CanPaste, "a busy clipboard is said, nothing is held");
        vm.Dispose();
    }

    /// <summary>T432 (H3 A): pasting what Windows copied or cut. A look-only folder takes nothing; a taken name asks; a
    /// network path, a missing file and a whole drive are refused; a cut moves only when its folder allows changes too,
    /// else it is copied and that is said (also after the question); a project's source is never moved.</summary>
    private static void T432ClipboardIn()
    {
        var (w, clip, vm) = S623Vm("s623-in");
        string from = Path.Combine(w.Root, "from"), to = Path.Combine(w.Free, "to");
        S621Write(Path.Combine(from, "a.txt"), "new");
        S621Write(Path.Combine(from, "100%TEMP%.txt"));
        S621Write(Path.Combine(from, "dir", "in.txt"));
        Directory.CreateDirectory(to);
        S621Go(vm, to);
        clip.Windows(false, Path.Combine(from, "a.txt"));
        True(vm.CanPaste, "there are files on the clipboard");
        S623Do(vm, vm.Paste());
        True(vm.MessageIsError && S623Names(to) == "", "a look-only folder takes nothing");
        vm.Grants.Add(w.Free);
        clip.Windows(false, Path.Combine(from, "a.txt"), Path.Combine(from, "dir"), Path.Combine(from, "100%TEMP%.txt"), @"\\server\share\n.txt", Path.Combine(from, "gone.txt"), Path.GetPathRoot(w.Root)!);
        S623Do(vm, vm.Paste());
        Eq("100%TEMP%.txt,a.txt,dir", S623Names(to), "files and folders copied, a % in a name is just a %");
        True(File.Exists(Path.Combine(to, "dir", "in.txt")), "with what is inside");
        True(vm.MessageIsError && vm.Message.Contains("3 個沒有完成", StringComparison.Ordinal) && vm.Message.Contains("網路位置", StringComparison.Ordinal), "the other three are said");
        True(clip.HasFiles, "a copy can be pasted again");

        File.WriteAllText(Path.Combine(to, "a.txt"), "old");
        clip.Windows(true, Path.Combine(from, "a.txt"));
        S623Do(vm, vm.Paste());
        True(vm.AskingConflict is { Move: false }, "a taken name asks; its folder allows no changes, so it will be a copy");
        S623Do(vm, vm.ResolveConflict(ExplorerConflict.KeepBoth));
        True(File.Exists(Path.Combine(to, "a (2).txt")) && File.Exists(Path.Combine(from, "a.txt")), "copied, the original is still there");
        True(vm.Message.Contains("原檔還在", StringComparison.Ordinal), "and that is said");

        vm.Grants.Add(from);
        clip.Windows(true, Path.Combine(from, "dir"));
        S621Go(vm, w.Free);
        S623Do(vm, vm.Paste());
        True(Directory.Exists(Path.Combine(w.Free, "dir")) && !Directory.Exists(Path.Combine(from, "dir")), "both folders allow changes: moved");
        True(!clip.HasFiles, "and the cut is used up");
        vm.Dispose();

        var ops = new ExplorerOps(vm.Policy, w.Bin, w.Data, p => p.EndsWith("a.txt", StringComparison.Ordinal));
        Eq(ExplorerCodes.SourceInUse, ops.Move([S621Item(Path.Combine(from, "a.txt"))], w.Free, ExplorerConflict.Ask)[0].Code, "a source is never moved");
        Eq("WHOLE_DRIVE", ops.Copy([S621Item(Path.GetPathRoot(w.Root)!)], to, ExplorerConflict.KeepBoth)[0].Code, "a whole drive is not copied");
    }

    /// <summary>T433 (H4 A): a drag from Windows over the list is answered "copy" where changes are allowed and "no"
    /// where not (also when the other program offers only a move); a drop copies into the folder shown, or into the
    /// folder it is dropped on.</summary>
    private static void T433DragIn()
    {
        var w = S621Make("s623-drag");
        string from = Path.Combine(w.Root, "from", "d.txt"), sub = Path.Combine(w.Free, "sub");
        S621Write(from);
        Directory.CreateDirectory(sub);
        var (win, vm, page) = S621Open(w);
        try
        {
            S621Go(vm, w.Free);
            var find = win.StorageProvider.TryGetFileFromPathAsync(new Uri(from));
            Pump(() => find.IsCompleted);
            var data = new DataTransfer();
            data.Add(DataTransferItem.CreateFile(find.Result ?? throw new InvalidOperationException("no storage file")));
            var answer = DragDropEffects.Link;
            page.AddHandler(DragDrop.DragOverEvent, (_, e) => answer = e.DragEffects, handledEventsToo: true);
            var list = Named<ListBox>(page, ExplorerPage.Names.List);
            Point Empty() => list.TranslatePoint(new Point(60, list.Bounds.Height - 20), win)!.Value;
            void Drag(Point at, DragDropEffects offered, bool drop)
            {
                win.DragDrop(at, RawDragEventType.DragEnter, data, offered, RawInputModifiers.None);
                win.DragDrop(at, RawDragEventType.DragOver, data, offered, RawInputModifiers.None);
                if (drop) win.DragDrop(at, RawDragEventType.Drop, data, offered, RawInputModifiers.None);
                Pump(() => vm.Working == 0 && !vm.Loading, 60);
            }
            const DragDropEffects all = DragDropEffects.Copy | DragDropEffects.Move;
            Drag(Empty(), all, drop: true);
            True(answer == DragDropEffects.None && S623Names(w.Free) == "sub", "a look-only folder: no");
            vm.Grants.Add(w.Free);
            Drag(Empty(), DragDropEffects.Move, drop: true);
            True(answer == DragDropEffects.None && S623Names(w.Free) == "sub", "only a move offered: no");
            Drag(Empty(), all, drop: true);
            Pump(() => File.Exists(Path.Combine(w.Free, "d.txt")) && vm.Working == 0 && !vm.Loading, 60);
            Eq(DragDropEffects.Copy, answer, "only ever a copy");
            True(File.Exists(Path.Combine(w.Free, "d.txt")) && File.Exists(from), "copied into the folder shown, the original stays");
            var row = list.ContainerFromIndex(vm.Items.ToList().FindIndex(i => i.Name == "sub"))!;
            Drag(row.TranslatePoint(new Point(60, 12), win)!.Value, all, drop: true);
            Pump(() => File.Exists(Path.Combine(sub, "d.txt")) && vm.Working == 0 && !vm.Loading, 60);
            Eq("d.txt", S623Names(sub), "dropped on a folder: into that folder");
        }
        finally { S621Close(win, vm); }
    }

    private static string GetText(this Control root) =>
        string.Join("\n", Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root).OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text));
}
