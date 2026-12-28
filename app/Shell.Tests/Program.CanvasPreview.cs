extern alias leafcore;

using Avalonia.Controls;
using Avalonia.LogicalTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Projects;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>Canvas preview (spec _handoff/CANVAS_PREVIEW_SPEC_zh_TW.md, P1-P5 A): the read-only 畫布（預覽） tab of the
/// 專案 page, off unless 設定 › 實驗功能 turns it on.</summary>
internal static partial class Program
{
    private static string CpMake(string name, params string[] files)
    {
        string root = NewDir(name);
        foreach (var f in files)
        {
            string path = Path.Combine(root, f);
            if (f.EndsWith('\\')) Directory.CreateDirectory(path);
            else S621Write(path, f);
        }
        return root;
    }

    private static string CpShape(CanvasPreviewTree t) =>
        string.Join(" ", t.Items.Select(i => new string('-', i.Depth) + i.Kind + ":" + i.Name + (i.More > 0 ? "+" + i.More : "")));

    /// <summary>T1040 (P2, P5 A): the tree of a project: the project, its folders, what is in them (folders first, then by
    /// name), the notes in their own group. Hidden files are left out, a link is not followed. The same each time; every
    /// item below the one it is in, no two in one place.</summary>
    private static void T1040CanvasTree()
    {
        string a = CpMake("cp-tree-a", @"b.txt", @"a.txt", @"z\", @"z\in.md", @"m\", @"m\deep\", @"m\deep\x.pdf");
        string b = CpMake("cp-tree-b", @"only.txt");
        File.SetAttributes(Path.Combine(a, "b.txt"), FileAttributes.Hidden);
        var notes = new List<(Guid, string)> { (Guid.NewGuid(), "第一則"), (Guid.NewGuid(), "第二則") };
        var t = CanvasPreview.Build("專題", [a, b], notes, null, "筆記");
        Eq("project:專題 -root:" + Path.GetFileName(a) + " -root:" + Path.GetFileName(b) + " -notes:筆記 --note:第一則 --note:第二則"
            + " --folder:m --folder:z --file:a.txt --file:only.txt ---folder:deep ---file:in.md ----file:x.pdf", CpShape(t),
            "level by level; folders first, then by name; the hidden b.txt left out");
        Eq(t.Items.Count - 1, t.Edges.Length, "one line from each item to the one it is in");
        True(t.Items.Select((it, i) => (it, i)).Where(x => x.it.Parent >= 0).All(x => t.Y[x.i] > t.Y[x.it.Parent]), "every item below the one it is in");
        var places = t.Items.Select((_, i) => (Math.Round(t.X[i]), Math.Round(t.Y[i]))).ToList();
        Eq(places.Count, places.Distinct().Count(), "no two in one place");
        var again = CanvasPreview.Build("專題", [a, b], notes, null, "筆記");
        True(t.X.SequenceEqual(again.X) && t.Y.SequenceEqual(again.Y), "the same each time");
        Eq((false, 0), (t.Cut, t.NotDrawn), "everything drawn");

        // many files in one folder: a grid of six next to its subfolders, not one long row
        string wide = CpMake("cp-tree-wide", Enumerable.Range(0, 30).Select(i => $"f{i:00}.txt").Append(@"sub\").Append(@"sub\s.txt").ToArray());
        var w = CanvasPreview.Build("寬", [wide], [], null, "筆記");
        var files = w.Items.Select((it, i) => (it, i)).Where(x => x.it.Kind == "file" && x.it.Depth == 2).ToList();
        Eq(CanvasPreview.GridColumns, files.Select(f => w.X[f.i]).Distinct().Count(), "six columns");
        Eq(5, files.Select(f => w.Y[f.i]).Distinct().Count(), "five rows");
        int sub = w.Items.ToList().FindIndex(i => i.Name == "sub");
        True(files.All(f => w.X[f.i] > w.X[sub]), "next to the subfolder, not over it");

        string target = CpMake("cp-tree-link-target", @"far.txt");
        if (CpJunction(Path.Combine(b, "link"), target))
        {
            var l = CanvasPreview.Build("連結", [b], [], null, "筆記");
            True(l.Items.Any(i => i.Name == "link") && !l.Items.Any(i => i.Name == "far.txt"), "a link is listed, not followed");
        }
    }

    private static bool CpJunction(string link, string target)
    {
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target])
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
            p.WaitForExit(10_000);
            return Directory.Exists(link);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }

    /// <summary>T1041 (P3 A): at most 2,000 items, one level at a time from the top; a folder whose contents do not fit
    /// says how many are left; notes too. Drawing one folder alone shows what is in it.</summary>
    private static void T1041CanvasLimit()
    {
        string root = NewDir("cp-limit");
        for (int f = 0; f < 3; f++)
            for (int i = 0; i < 900; i++) S621Write(Path.Combine(root, $"夾{f}", $"{i:000}.txt"));
        var t = CanvasPreview.Build("多", [root], [], null, "筆記");
        True(t.Items.Count <= CanvasPreview.MaxItems, "2,000 at most: " + t.Items.Count);
        True(t.Cut, "it says so");
        Eq("夾0,夾1", string.Join(",", t.Items.Where(i => i.Kind == "folder" && i.More == 0).Select(i => i.Name)), "the first two folders fit");
        Eq(900, t.Items.Single(i => i.Name == "夾2").More, "the third says 還有 900 個");
        Eq(900, t.NotDrawn, "and the count says how many are not drawn");

        var small = CanvasPreview.Build("少", [root], [(Guid.NewGuid(), "甲"), (Guid.NewGuid(), "乙"), (Guid.NewGuid(), "丙")], null, "筆記", max: 5);
        Eq("project:少 -root:" + Path.GetFileName(root) + "+3 -notes:筆記+1 --note:甲 --note:乙", CpShape(small),
            "five at most: the notes that fit, the rest counted; the folder's three folders counted");

        var alone = CanvasPreview.Build("多", [root], [(Guid.NewGuid(), "甲")], Path.Combine(root, "夾2"), "筆記");
        Eq((901, "folder:夾2", false), (alone.Items.Count, alone.Items[0].Kind + ":" + alone.Items[0].Name, alone.Cut), "one folder alone: all of it, no notes");
    }

    /// <summary>T1042 (P1 A): 實驗功能 › 專案畫布（預覽） is off at first and the tab is not there. Turned on in 設定 (kept in
    /// the settings file), the tab is there after 檔案 and draws the project, with its notes; 隱藏連線 leaves only the shapes
    /// and keeps where you are; turned off while the tab is shown, the page goes back to 檔案.</summary>
    private static void T1042CanvasTab()
    {
        string leaf = NewDir("cp-tab-leaf"), folder = CpMake("cp-tab-files", @"a.txt", @"sub\", @"sub\b.txt"), shell = NewDir("cp-tab-shell");
        var (window, vm, page, pvm, seed, _) = S610Open(leaf, folder, writable: false, shellData: shell);
        try
        {
            var tab = Named<RadioButton>(page, ProjectsPage.Names.TabCanvas);
            False(vm.Prefs.CanvasPreview, "off at first");
            False(tab.IsVisible, "no tab");
            S610Type(page, ProjectsPage.Names.NoteTitle, "計畫");
            S69Click(page, ProjectsPage.Names.NewNote);
            Pump(() => !pvm.Busy);

            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => S621Has(window, "LabCanvas_on"));
            True(Named<RadioButton>(window, "LabCanvas_off").IsChecked == true, "設定 shows it off");
            Named<RadioButton>(window, "LabCanvas_on").IsChecked = true;
            Pump(() => vm.Prefs.CanvasPreview);
            True(new ShellSettings { DataDirectory = shell }.LoadCanvasPreview(), "kept in the settings file");
            vm.Navigate(ShellViewModel.ProjectsKey);
            Pump(() => tab.IsVisible);
            var segments = tab.GetLogicalParent()!.GetLogicalChildren().OfType<RadioButton>().Select(r => r.Name).ToList();
            Eq(1, segments.IndexOf(ProjectsPage.Names.TabCanvas), "after 檔案: " + string.Join(",", segments));
            Eq(vm.T("projects.tab.canvas"), tab.Content, "畫布（預覽）");

            tab.IsChecked = true;
            Pump(() => pvm.Canvas is not null && page.CanvasView.Surface.Scene is not null, 20);
            var tree = pvm.Canvas!;
            Eq(ProjectsViewModel.CanvasTab, pvm.Tab, "the tab is shown");
            True(page.CanvasView.IsEffectivelyVisible, "and its view");
            True(tree.Items.Any(i => i.Kind == "note" && i.Name == "計畫") && tree.Items.Any(i => i.Name == "b.txt"), "the project's folders and notes");
            var scene = page.CanvasView.Surface.Scene!;
            Eq((tree.Items.Count, tree.Edges.Length), (scene.Nodes.Length, scene.Edges.Length), "the note graph's surface draws it");
            Eq(string.Format(System.Globalization.CultureInfo.CurrentCulture, vm.T("projects.canvas.count"), tree.Items.Count, 0), S69Text(page, CanvasPreviewView.Names.Status), "how many");
            page.CanvasView.Surface.ZoomBy(2);
            var camera = page.CanvasView.Surface.Camera;
            Named<CheckBox>(page, CanvasPreviewView.Names.Lines).IsChecked = true;
            Pump(() => page.CanvasView.Surface.Scene!.Edges.Length == 0);
            Eq(0, page.CanvasView.Surface.Scene!.Edges.Length, "隱藏連線: only the shapes");
            Eq(camera, page.CanvasView.Surface.Camera, "and you stay where you were");
            Named<CheckBox>(page, CanvasPreviewView.Names.Lines).IsChecked = false;
            Pump(() => page.CanvasView.Surface.Scene!.Edges.Length > 0);

            File.WriteAllText(Path.Combine(folder, "new.txt"), "n");
            S69Click(page, CanvasPreviewView.Names.Refresh);
            Pump(() => pvm.Canvas!.Items.Any(i => i.Name == "new.txt"), 20);
            True(pvm.Canvas!.Items.Any(i => i.Name == "new.txt"), "重新整理: the folders as they are now");

            vm.Prefs.CanvasPreview = false;
            Pump(() => pvm.Tab == 0 && !tab.IsVisible);
            True(pvm.Tab == 0 && !tab.IsVisible, "turned off: back to 檔案, no tab");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T1043 (P4 A): a double click. A file opens as in the 檔案總管; a note opens in 文件筆記; a folder is drawn
    /// alone, with 回到整個專案; a file that is gone says so.</summary>
    private static void T1043CanvasOpen()
    {
        string leaf = NewDir("cp-open-leaf"), folder = CpMake("cp-open-files", @"a.zzq", @"gone.zzq", @"sub\", @"sub\b.zzq");
        var opened = new List<string>();
        var (window, vm, page, pvm, seed, _) = S610Open(leaf, folder, writable: false, openInSystem: opened.Add);
        try
        {
            S610Type(page, ProjectsPage.Names.NoteTitle, "記事");
            S69Click(page, ProjectsPage.Names.NewNote);
            Pump(() => !pvm.Busy);
            vm.Prefs.CanvasPreview = true;
            Pump(() => true);
            pvm.SetTab(ProjectsViewModel.CanvasTab);
            Pump(() => pvm.Canvas is not null, 20);
            Guid Id(string name) => pvm.Canvas!.Items.First(i => i.Name == name).Id;

            CpWait(pvm.ActivateCanvas(Id("a.zzq")));
            Eq(Path.Combine(folder, "a.zzq"), opened.LastOrDefault(), "a file: opened as the 檔案總管 does (here: Windows)");

            File.Delete(Path.Combine(folder, "gone.zzq"));
            CpWait(pvm.ActivateCanvas(Id("gone.zzq")));
            Eq(vm.T("projects.canvas.gone"), pvm.Message, "gone: said so");

            CpWait(pvm.ActivateCanvas(Id("sub")));
            Pump(() => pvm.Canvas?.Focus is not null && !pvm.CanvasBuilding, 20);
            Eq("folder:sub -file:b.zzq", CpShape(pvm.Canvas!), "a folder: drawn alone");
            Pump(() => Named<Button>(page, CanvasPreviewView.Names.Whole).IsVisible);
            S69Click(page, CanvasPreviewView.Names.Whole);
            Pump(() => pvm.Canvas?.Focus is null && !pvm.CanvasBuilding, 20);
            True(pvm.Canvas!.Items[0].Kind == "project" && !Named<Button>(page, CanvasPreviewView.Names.Whole).IsVisible, "回到整個專案");

            CpWait(pvm.ActivateCanvas(Id("記事")));
            Pump(() => pvm.OpenNote is not null && !pvm.Busy);
            Eq((2, "記事"), (pvm.Tab, pvm.OpenNote?.Title), "a note: opened in 文件筆記");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    private static void CpWait(Task t) => Pump(() => t.IsCompleted, 20);

    /// <summary>T1044 (spec 1): read only. Showing, hiding lines, refreshing, drawing a folder alone and going back change no
    /// file in the project's folder and add no row to the project's record.</summary>
    private static void T1044CanvasReadOnly()
    {
        string leaf = NewDir("cp-ro-leaf"), folder = CpMake("cp-ro-files", @"a.txt", @"sub\", @"sub\b.txt");
        var (window, vm, page, pvm, seed, _) = S610Open(leaf, folder, writable: true);
        try
        {
            string Snapshot() => string.Join("|", Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
                .Select(p => p + "@" + File.GetLastWriteTimeUtc(p).Ticks + "#" + (File.Exists(p) ? new FileInfo(p).Length : -1)));
            string before = Snapshot();
            int ops = seed.Reg.ListFileOperations(S69Me, pvm.Project!.Id, 100).Value.Count;
            vm.Prefs.CanvasPreview = true;
            pvm.SetTab(ProjectsViewModel.CanvasTab);
            Pump(() => pvm.Canvas is not null, 20);
            pvm.SetCanvasLines(false);
            CpWait(pvm.LoadCanvas());
            CpWait(pvm.ActivateCanvas(pvm.Canvas!.Items.First(i => i.Name == "sub").Id));
            CpWait(pvm.CanvasWhole());
            Pump(() => !pvm.CanvasBuilding);
            Eq(before, Snapshot(), "no file changed");
            Eq(ops, seed.Reg.ListFileOperations(S69Me, pvm.Project!.Id, 100).Value.Count, "no row added to the record");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T1045 (spec 4): 20,000 files in the project's folder: the tab is drawn (2,000 at most) without holding up the
    /// screen (longest UI-thread slice under 1.5 s).</summary>
    private static void T1045CanvasBig()
    {
        string leaf = NewDir("cp-big-leaf"), folder = NewDir("cp-big-files");
        for (int f = 0; f < 40; f++)
        {
            string d = Path.Combine(folder, $"d{f:00}");
            Directory.CreateDirectory(d);
            for (int i = 0; i < 500; i++) File.WriteAllText(Path.Combine(d, $"{i:000}.txt"), "");
        }
        var (window, vm, page, pvm, seed, _) = S610Open(leaf, folder, writable: false);
        try
        {
            vm.Prefs.CanvasPreview = true;
            double before = _maxUiSlice;
            _maxUiSlice = 0;
            pvm.SetTab(ProjectsViewModel.CanvasTab);
            Pump(() => pvm.Canvas is not null && page.CanvasView.Surface.Scene is not null, 60);
            page.CanvasView.Surface.ZoomBy(0.5);
            page.CanvasView.Surface.PanBy(200, 100);
            Pump(() => true);
            True(pvm.Canvas!.Items.Count <= CanvasPreview.MaxItems && pvm.Canvas.Cut, "2,000 at most, and it says so");
            True(_maxUiSlice < 1.5, "the screen was not held up: " + _maxUiSlice.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) + " s");
            _maxUiSlice = Math.Max(before, _maxUiSlice);
        }
        finally { Close(window, vm); seed.Dispose(); }
    }
}
