extern alias leafcore;

using Avalonia.Controls;
using Avalonia.LogicalTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Canvas;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Projects;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>The 畫布 tab of the 專案 page. These six tests were the canvas preview's (spec CANVAS_PREVIEW, P1-P5 A); VW1 (spec
/// _handoff/VW1_CANVAS_SKELETON_SPEC_zh_TW.md, C1 A, the user's OK of 2026-12-29) changed what they check to the 專案畫布 that
/// replaced it: left to right, folders folded past 200, 5,000 cards, double click folds, what the user changes is kept in
/// Leaf's own folder. Still off unless 設定 › 實驗功能 turns it on.</summary>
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

    private static string CpShape(CanvasLayout l) =>
        string.Join(" ", l.Cards.Select(c => new string('-', c.Depth) + c.Kind + ":" + c.Name + (c.Folded && c.Inside > 0 ? "+" + c.Inside : "")));

    private static CanvasInput CpInput(string project, IReadOnlyList<string> roots, IReadOnlyList<(Guid, string)>? notes = null,
        IReadOnlyDictionary<string, CanvasOverride>? changes = null) =>
        new(project, roots.Select(r => (Guid.NewGuid(), r)).ToList(), notes ?? [], new Dictionary<string, Guid>(), [],
            changes ?? new Dictionary<string, CanvasOverride>(), "筆記");

    /// <summary>No two cards overlap.</summary>
    private static bool CpApart(CanvasLayout l)
    {
        var boxes = Enumerable.Range(0, l.Cards.Count).Select(i => new Avalonia.Rect(l.X[i], l.Y[i], ProjectCanvas.CardW, ProjectCanvas.CardH))
            .OrderBy(r => r.X).ThenBy(r => r.Y).ToList();
        for (int i = 0; i < boxes.Count; i++)
            for (int j = i + 1; j < boxes.Count && boxes[j].X < boxes[i].Right; j++)
                if (boxes[i].Intersects(boxes[j])) return false;
        return true;
    }

    /// <summary>T1040 (VW1 C3, C4 A): the tree of a project: the project, its folders, what is in them (folders first, then by
    /// name), the notes in their own group; from left to right (each card in the column after the one it is in, what is in a
    /// folder one under the other); the same each time, no two cards overlapping. Hidden files are left out, a link is not followed.</summary>
    private static void T1040CanvasTree()
    {
        string a = CpMake("cp-tree-a", @"b.txt", @"a.txt", @"z\", @"z\in.md", @"m\", @"m\deep\", @"m\deep\x.pdf");
        string b = CpMake("cp-tree-b", @"only.txt");
        File.SetAttributes(Path.Combine(a, "b.txt"), FileAttributes.Hidden);
        var notes = new List<(Guid, string)> { (Guid.NewGuid(), "第一則"), (Guid.NewGuid(), "第二則") };
        var input = CpInput("專題", [a, b], notes);
        var t = ProjectCanvas.Build(input);
        Eq("project:專題 -root:" + Path.GetFileName(a) + " -root:" + Path.GetFileName(b) + " -notes:筆記 --folder:m --folder:z --file:a.txt"
            + " --file:only.txt --note:第一則 --note:第二則 ---folder:deep ---file:in.md ----file:x.pdf", CpShape(t),
            "level by level; folders first, then by name; the hidden b.txt left out");
        Eq(t.Cards.Count - 1, t.Edges.Length, "one line from each card to the one it is in");
        True(t.Cards.Select((c, i) => (c, i)).Where(x => x.c.Parent >= 0).All(x => t.X[x.i] > t.X[x.c.Parent]), "every card to the right of the one it is in");
        True(t.Cards.Select((c, i) => (c, i)).All(x => Math.Abs(t.X[x.i] - x.c.Depth * ProjectCanvas.Column) < 0.01), "one column for each level");
        True(CpApart(t), "no two cards overlap");
        var again = ProjectCanvas.Build(input);
        True(t.X.SequenceEqual(again.X) && t.Y.SequenceEqual(again.Y) && CpShape(t) == CpShape(again), "the same each time");
        Eq(0, t.FoldedForRoom, "nothing folded for room");
        Eq((3, false), (t.Cards.Single(c => c.Name == Path.GetFileName(a)).Inside, t.Cards.Single(c => c.Name == "m").Folded), "a folder says how many are in it");

        // many files in one folder: one column, one under the other, in order
        string wide = CpMake("cp-tree-wide", Enumerable.Range(0, 30).Select(i => $"f{i:00}.txt").Append(@"sub\").Append(@"sub\s.txt").ToArray());
        var w = ProjectCanvas.Build(CpInput("寬", [wide]));
        var files = w.Cards.Select((c, i) => (c, i)).Where(x => x.c.Kind == "file" && x.c.Depth == 2).ToList();
        Eq(1, files.Select(f => w.X[f.i]).Distinct().Count(), "one column");
        True(files.Zip(files.Skip(1)).All(p => w.Y[p.Second.i] - w.Y[p.First.i] >= ProjectCanvas.Row - 0.01), "one under the other, in order");
        int sub = w.Cards.ToList().FindIndex(c => c.Name == "sub");
        True(w.Y[sub] < w.Y[files[0].i], "the folder first");
        True(CpApart(w), "no two cards overlap");

        string target = CpMake("cp-tree-link-target", @"far.txt");
        if (CpJunction(Path.Combine(b, "link"), target))
        {
            var l = ProjectCanvas.Build(CpInput("連結", [b]));
            True(l.Cards.Any(c => c.Name == "link") && !l.Cards.Any(c => c.Name == "far.txt"), "a link is listed, not followed");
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

    /// <summary>T1041 (VW1 C5 A): a folder with more than 200 things is folded and says how many; opened, it is drawn. At most
    /// 5,000 cards, added one level at a time from the left: the folders that do not fit are folded and counted. The notes
    /// fold past 200 too.</summary>
    private static void T1041CanvasLimit()
    {
        Eq((5000, 200), (ProjectCanvas.MaxCards, ProjectCanvas.FoldOver), "5,000 cards, 200 in a folder");
        string root = NewDir("cp-limit");
        for (int f = 0; f < 3; f++)
            for (int i = 0; i < 900; i++) S621Write(Path.Combine(root, $"夾{f}", $"{i:000}.txt"));
        var t = ProjectCanvas.Build(CpInput("多", [root]));
        Eq("project:多 -root:" + Path.GetFileName(root) + " --folder:夾0+900 --folder:夾1+900 --folder:夾2+900", CpShape(t), "past 200: folded, with how many");
        Eq(0, t.FoldedForRoom, "not for room");

        var open = new Dictionary<string, CanvasOverride>();
        foreach (var c in t.Cards.Where(c => c.Kind == "folder")) open[c.Key] = new CanvasOverride { Key = c.Key, Open = true };
        var all = ProjectCanvas.Build(CpInput("多", [root], changes: open));
        Eq(5 + 2700, all.Cards.Count, "opened: all drawn");
        var some = ProjectCanvas.Build(CpInput("多", [root], changes: open), max: 1000);
        Eq((905, 2), (some.Cards.Count, some.FoldedForRoom), "1,000 at most: the first fits, the other two are folded for room");
        True(some.Cards.Where(c => c.Name is "夾1" or "夾2").All(c => c is { Folded: true, ForRoom: true, Inside: 900 }), "and say so");

        var many = Enumerable.Range(0, 250).Select(i => (Guid.NewGuid(), $"筆記{i:000}")).ToList();
        var n = ProjectCanvas.Build(CpInput("筆", [], many));
        Eq("project:筆 -notes:筆記+250", CpShape(n), "250 notes: folded");
    }

    /// <summary>T1042 (VW1 C1 A): 實驗功能 › 專案畫布 is off at first and the tab is not there. Turned on in 設定 (kept in the settings
    /// file), the tab 畫布 is there after 檔案 and draws the project, with its notes; 隱藏連線 keeps where you are; 重新整理 shows
    /// the folders as they are now; turned off while the tab is shown, the page goes back to 檔案.</summary>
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
            Eq(vm.T("projects.tab.canvas"), tab.Content, "畫布");

            tab.IsChecked = true;
            CpReady(pvm);
            Pump(() => page.CanvasView.Surface.Layout is not null, 30);
            var layout = pvm.Canvas!;
            Eq(ProjectsViewModel.CanvasTab, pvm.Tab, "the tab is shown");
            True(page.CanvasView.IsEffectivelyVisible, "and its view");
            True(layout.Cards.Any(c => c.Kind == "note" && c.Name == "計畫") && layout.Cards.Any(c => c.Name == "b.txt"), "the project's folders and notes");
            True(ReferenceEquals(layout, page.CanvasView.Surface.Layout), "the canvas surface draws it");
            Eq(string.Format(System.Globalization.CultureInfo.CurrentCulture, vm.T("projects.canvas.count"), layout.Cards.Count),
                S69Text(page, ProjectCanvasView.Names.Status), "how many");
            page.CanvasView.Surface.ZoomBy(2);
            var camera = page.CanvasView.Surface.Camera;
            Named<CheckBox>(page, ProjectCanvasView.Names.Lines).IsChecked = true;
            Pump(() => !page.CanvasView.Surface.Lines);
            True(!pvm.CanvasLines && !page.CanvasView.Surface.Lines, "隱藏連線: only the cards");
            Eq(camera, page.CanvasView.Surface.Camera, "and you stay where you were");
            Named<CheckBox>(page, ProjectCanvasView.Names.Lines).IsChecked = false;
            Pump(() => page.CanvasView.Surface.Lines);

            File.WriteAllText(Path.Combine(folder, "new.txt"), "n");
            S69Click(page, ProjectCanvasView.Names.Refresh);
            Pump(() => pvm.Canvas!.Cards.Any(c => c.Name == "new.txt"), 20);
            True(pvm.Canvas!.Cards.Any(c => c.Name == "new.txt"), "重新整理: the folders as they are now");

            vm.Prefs.CanvasPreview = false;
            Pump(() => pvm.Tab == 0 && !tab.IsVisible);
            True(pvm.Tab == 0 && !tab.IsVisible, "turned off: back to 檔案, no tab");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T1043 (VW1 C8 A): a double click. A file opens as in the 檔案總管; a note opens in 文件筆記; a folder folds, and
    /// opens again.</summary>
    private static void T1043CanvasOpen()
    {
        string leaf = NewDir("cp-open-leaf"), folder = CpMake("cp-open-files", @"a.zzq", @"sub\", @"sub\b.zzq");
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
            CpReady(pvm);
            string Key(string name) => pvm.Canvas!.Cards.First(c => c.Name == name).Key;

            CpWait(pvm.ActivateCanvas(Key("a.zzq")));
            Eq(Path.Combine(folder, "a.zzq"), opened.LastOrDefault(), "a file: opened as the 檔案總管 does (here: Windows)");

            CpWait(pvm.ActivateCanvas(Key("sub")));
            CpReady(pvm);
            True(pvm.Canvas!.Cards.Single(c => c.Name == "sub").Folded && !pvm.Canvas.Cards.Any(c => c.Name == "b.zzq"), "a folder: folded");
            CpWait(pvm.ActivateCanvas(Key("sub")));
            CpReady(pvm);
            True(!pvm.Canvas!.Cards.Single(c => c.Name == "sub").Folded && pvm.Canvas.Cards.Any(c => c.Name == "b.zzq"), "and opened again");

            CpWait(pvm.ActivateCanvas(Key("記事")));
            Pump(() => pvm.OpenNote is not null && !pvm.Busy);
            Eq((2, "記事"), (pvm.Tab, pvm.OpenNote?.Title), "a note: opened in 文件筆記");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    private static void CpWait(Task t) => Pump(() => t.IsCompleted, 30);

    /// <summary>The canvas is worked out and the file IDs are made.</summary>
    private static void CpReady(ProjectsViewModel pvm) => Pump(() => pvm.Canvas is not null && !pvm.CanvasBuilding && !pvm.CanvasSorting, 60);

    /// <summary>T1044 (VW1 C6 A, spec 0): what the user changes is kept in Leaf's own folder, never the project's. Showing,
    /// moving a card, folding, hiding the lines, 重新排列 and 重新整理 change no file in the project's folder and add no row to
    /// the project's record of file operations; the canvas file (<c>dsp.canvas/2</c>) is in Leaf's projects folder.</summary>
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
            CpReady(pvm);
            string sub = pvm.Canvas!.Cards.Single(c => c.Name == "sub").Key;
            pvm.MoveCanvas([sub], 40, 80);
            pvm.SetCanvasLines(false);
            CpWait(pvm.FoldCanvas(sub, false));
            CpReady(pvm);
            pvm.RearrangeCanvas();
            CpWait(pvm.LoadCanvas());
            CpReady(pvm);
            pvm.SaveCanvasNow();
            CpWait(pvm.CanvasSaved);
            Eq(before, Snapshot(), "no file changed in the project's folder");
            Eq(ops, seed.Reg.ListFileOperations(S69Me, pvm.Project!.Id, 100).Value.Count, "no row added to the record");
            string file = pvm.CanvasFile!;
            Eq(Path.Combine(pvm.BaseFolder!, "canvas", pvm.Project!.Id.Value.ToString("N"), "auto.tncanvas"), file, "projects\\canvas\\<專案 ID>\\auto.tncanvas");
            True(File.Exists(file) && !file.StartsWith(folder, StringComparison.OrdinalIgnoreCase), "kept in Leaf's folder, not the project's");
            var doc = CanvasArchive.Load(file).Document;
            Eq(CanvasArchive.FormatV2, doc.Format, "dsp.canvas/2");
            True(doc.Overrides!.Any(o => o.Key == sub && o.Open == false && o.Dx is null) && doc.View!.Lines == false,
                "only what was changed: folded (the move undone by 重新排列), lines hidden");
            Eq(0, doc.Nodes.Count + doc.Edges.Count, "no cards or lines copied in");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T1045 (VW1 spec 4): 20,000 files in the project's folder: the file IDs are made and the tab is drawn without
    /// holding up the screen (longest UI-thread slice under 1.5 s); its 40 folders of 500 are folded; one opened is drawn too.</summary>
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
            CpReady(pvm);
            Pump(() => page.CanvasView.Surface.Layout is not null, 20);
            page.CanvasView.Surface.ZoomBy(0.5);
            page.CanvasView.Surface.PanBy(200, 100);
            Pump(() => true);
            Eq(42, pvm.Canvas!.Cards.Count, "the project, its folder and 40 folded folders");
            True(pvm.Canvas.Cards.Where(c => c.Kind == "folder").All(c => c is { Folded: true, Inside: 500 }), "each folded, with 500");
            True(pvm.Canvas.Cards.Where(c => c.Kind == "folder").All(c => c.Asset is not null), "the file IDs were made");
            CpWait(pvm.FoldCanvas(pvm.Canvas.Cards.First(c => c.Name == "d07").Key, true));
            CpReady(pvm);
            Eq(542, pvm.Canvas!.Cards.Count, "one opened");
            True(_maxUiSlice < 1.5, "the screen was not held up: " + _maxUiSlice.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) + " s");
            _maxUiSlice = Math.Max(before, _maxUiSlice);
        }
        finally { Close(window, vm); seed.Dispose(); }
    }
}
