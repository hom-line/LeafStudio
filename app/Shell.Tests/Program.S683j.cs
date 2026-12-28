using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.UI.Controls;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Notes.UI.Views;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.83j (J1-J10 all A, the user 2026-12-25): the notes graph's colour groups, legend, card, click to open,
/// back to the graph, right-click menu, rename and new link. Only the tests' own temp folders are written.</summary>
internal static partial class Program
{
    private static NoteIndexEntry Entry683j(string root, string relDir, string title) => new()
    {
        Path = Path.Combine(root, relDir, title + ".tnote"), Kind = ".tnote", Root = root, DocumentId = Guid.NewGuid(), Title = title,
        Status = NotesIndexer.Verified,
    };

    /// <summary>T800 (J1-J3): the first folder under the notes folder is the group; the 10 biggest get 10 different
    /// colours and shapes, the rest are "other" (a coloured one stands alone); several notes folders say which.</summary>
    private static void T800GraphGroups()
    {
        string root = @"C:\notes-t800";
        var entries = new List<NoteIndexEntry>();
        for (int g = 0; g < 12; g++)
            for (int n = 0; n <= 12 - g; n++) entries.Add(Entry683j(root, $"g{g:D2}", $"g{g}-n{n}"));
        entries.Add(Entry683j(root, "", "top"));
        entries.Add(Entry683j(root, @"g00\deeper", "deep"));
        string Tx(string k) => k;
        var p = GraphCategories.Build(entries, new GraphColorSettings(), Tx);
        Eq(11, p.Items.Length, "10 groups and other");
        Eq(10, p.Items.Take(10).Select(i => i.Color).Distinct().Count(), "10 different colours");
        Eq("0,1,2,3,4,5,6,7,8,9", string.Join(",", p.Items.Take(10).Select(i => i.Shape)), "10 different shapes");
        Eq("g00", p.Items[0].Label, "the biggest group first (a deeper folder counts for its first folder)");
        Eq(14, p.Items[0].Count, "g00 with its deeper note");
        True(p.Items[^1].IsOther && p.Items[^1].Label == "graph.cat.other", "the last is other");
        Eq(-1, p.Items[^1].Shape, "other is a plain circle");
        var deep = entries.Single(e => e.Title == "deep");
        Eq(0, p.Of[deep.DocumentId], "the deeper note is in g00");
        var top = entries.Single(e => e.Title == "top");
        True(p.OtherMembers.Any(m => m.Label == "graph.cat.top"), "a note directly in the notes folder is (top level); with one note it is in other");
        Eq(3, p.OtherMembers.Length, "g10, g11 and (top level) in other");
        string g11 = root + "|g11";
        var custom = new GraphColorSettings();
        custom.Colors[g11] = "#123456";
        var p2 = GraphCategories.Build(entries, custom, Tx);
        True(p2.Items.Any(i => i.Key == g11 && i.IsCustom && GraphCategories.Hex(i.Color) == "#123456"), "a coloured folder in other stands alone");
        Eq(2, p2.OtherMembers.Length, "two left in other");
        string second = @"D:\more";
        var two = GraphCategories.Build([.. entries.Take(3), Entry683j(second, "x", "m")], new GraphColorSettings(), Tx);
        True(two.Items.Any(i => i.Label == "notes-t800／g00") && two.Items.Any(i => i.Label == "more／x"), "two notes folders: the label says which");
        Eq(null, GraphCategories.ParseColor("red"), "not a colour");
        Eq("#ABCDEF", GraphCategories.Hex(GraphCategories.ParseColor("abcdef")!.Value), "a colour without #");
    }

    private static string s_data683j = "";
    private static ShellView? s_view683j;

    private static (Window Window, MainView Main, AllNotesViewModel Notes, GraphView View, GraphSurface Surface, GraphViewModel Vm) OpenGraph683j(string tag, int count = 4)
    {
        string root = NewDir(tag);
        Directory.CreateDirectory(Path.Combine(root, "課程"));
        Directory.CreateDirectory(Path.Combine(root, "專案"));
        for (int i = 1; i <= count; i++) SaveNote(Path.Combine(root, i % 2 == 0 ? "課程" : "專案"), $"Note {i}", $"Body {i} [[Note {(i % count) + 1}]]");
        SaveNote(root, "Top note", "Body [[Note 1]]");
        string shell = NewDir(tag + "-shell");
        new ShellSettings { DataDirectory = shell }.SaveLanguageChoice("zh-TW");
        var (window, vm, view) = Open(Services(NotesEnv([root], out s_data683j), shell));
        s_view683j = view;
        vm.Prefs.Animations = ShellSettings.AnimationsOff;
        vm.Navigate("notes");
        var notes = vm.Notes!;
        Pump(() => !notes.IsLoading && notes.Entries.Count == count + 1, 10);
        var main = view.CurrentPage as MainView ?? view.CurrentPage!.GetVisualDescendants().OfType<MainView>().First();
        notes.OpenGraphCommand.Execute(null);
        Pump(() => notes.Graph is { IsBusy: false, Scene.Final: true }, 20);
        var gv = main.GetVisualDescendants().OfType<GraphView>().First();
        var surface = gv.GetVisualDescendants().OfType<GraphSurface>().First();
        Pump(() => surface.LastDrawnNodes == count + 1, 10);
        return (window, main, notes, gv, surface, notes.Graph!);
    }

    private static Guid Id683j(AllNotesViewModel notes, string title) => notes.Entries.Single(e => e.Title == title).DocumentId;

    /// <summary>T801 (J4, J5): a group's colour and hiding are kept (graph_colors.json in the notes' data folder) and come back
    /// with the next graph; a hidden group is not drawn and cannot be pointed at; the legend says how many are hidden.</summary>
    private static void T801GraphColoursKept()
    {
        var (window, main, notes, gv, surface, vm) = OpenGraph683j("t801");
        try
        {
            var course = vm.Palette.Items.Single(i => i.Label == "課程");
            True(vm.SetColor(course.Key, "#123456"), "a colour");
            False(vm.SetColor(course.Key, "nope"), "not a colour");
            Eq("#123456", GraphCategories.Hex(vm.Palette.Items.Single(i => i.Key == course.Key).Color), "the new colour");
            vm.SetHidden(course.Key, true);
            Pump(() => surface.LastDrawnNodes == 3, 5);
            Eq(3, surface.LastDrawnNodes, "the two 課程 notes are not drawn");
            var hiddenNote = Id683j(notes, "Note 2");
            Eq(null, surface.ScreenPointOf(hiddenNote) is { } hp ? surface.HitTest(hp) : null, "a hidden note cannot be pointed at");
            Pump(() => gv.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Name == "GraphLegendHidden"), 5);
            Eq("已藏 1 類", gv.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == "GraphLegendHidden").Text, "the legend says so");
            True(gv.GetVisualDescendants().OfType<Button>().Any(b => b.Name == "Swatch:" + course.Key), "the legend has its colour button");
            string file = Path.Combine(s_data683j, "graph_colors.json");
            True(File.Exists(file), "kept in the notes' data folder");
            notes.CloseGraph();
            notes.OpenGraphCommand.Execute(null);
            Pump(() => notes.Graph is { IsBusy: false, Scene.Final: true }, 20);
            var again = notes.Graph!.Palette.Items.Single(i => i.Key == course.Key);
            True(again.Hidden && GraphCategories.Hex(again.Color) == "#123456", "the next graph keeps both");
            notes.Graph.SetHidden(course.Key, false);
            notes.Graph.SetColor(course.Key, null);
            True(!notes.Graph.Palette.Items.Single(i => i.Key == course.Key).IsCustom, "恢復預設");
        }
        finally { window.Close(); }
    }

    /// <summary>T802 (J6, J7): resting on a note shows its card (title, folder, modified, links) after 0.3 s and moves the
    /// side panel to it; leaving hides the card and keeps the panel.</summary>
    private static void T802GraphHoverCard()
    {
        var (window, main, notes, gv, surface, vm) = OpenGraph683j("t802");
        try
        {
            var id = Id683j(notes, "Note 1");
            surface.SetHover(id);
            Eq(id, surface.HoveredId, "the note under the pointer");
            True(gv.HoverCard is not { IsVisible: true }, "no card at once");
            var sw = Stopwatch.StartNew();
            Pump(() => gv.HoverCard is { IsVisible: true }, 3);
            True(sw.Elapsed.TotalSeconds >= 0.25, $"the card waits about 0.3 s ({sw.Elapsed.TotalSeconds:0.00} s)");
            var texts = gv.HoverCard!.GetVisualDescendants().OfType<TextBlock>().ToDictionary(t => t.Name ?? "", t => t.Text ?? "");
            Eq("Note 1", texts["CardTitle"], "title");
            Eq("專案", texts["CardFolder"], "folder");
            True(texts["CardModified"].StartsWith("修改：", StringComparison.Ordinal), "modified");
            Eq("2 篇連到這篇 · 這篇連到 1 篇", texts["CardLinks"], "links");
            Eq(id, vm.SelectedId, "the side panel follows the pointer (J7)");
            surface.SetHover(null);
            Pump(() => true);
            True(gv.HoverCard is { IsVisible: false }, "the card goes away");
            Eq(id, vm.SelectedId, "the panel keeps the last note");
        }
        finally { window.Close(); }
    }

    private static void ClickNode683j(Window w, GraphSurface surface, Guid id)
    {
        var p = surface.ScreenPointOf(id) ?? throw new InvalidOperationException("not drawn");
        var at = surface.TranslatePoint(p, w) ?? throw new InvalidOperationException("not on screen");
        w.MouseMove(at, RawInputModifiers.None);
        w.MouseDown(at, MouseButton.Left, RawInputModifiers.None);
        w.MouseUp(at, MouseButton.Left, RawInputModifiers.None);
        Pump(() => true);
    }

    /// <summary>T803 (I7, J9): one click opens the note; 返回, Alt+← and the mouse's back button go back to the same graph
    /// (same zoom and place, the note rings once); a note opened from 所有筆記 goes back there.</summary>
    private static void T803GraphClickAndBack()
    {
        var (window, main, notes, gv, surface, vm) = OpenGraph683j("t803");
        try
        {
            surface.ZoomBy(1.3);
            surface.PanBy(25, -10);
            var camera = surface.Camera;
            // the note nearest the middle (zooming in can push the others off the surface)
            var mid = new Point(surface.Bounds.Width / 2, surface.Bounds.Height / 2);
            var id = notes.Entries.Select(e => e.DocumentId).Where(g => surface.ScreenPointOf(g) is not null)
                .OrderBy(g => Point.Distance(surface.ScreenPointOf(g)!.Value, mid)).First();
            ClickNode683j(window, surface, id);

            Pump(() => notes.Detail is { Loading: false }, 10);
            Eq(id, notes.Detail!.Entry.DocumentId, "one click opened the note");
            True(!notes.IsGraphOpen && notes.HasGraphBehind, "the graph waits behind");
            var back = main.GetVisualDescendants().OfType<Button>().First(b => b.Name == "DetailBack");
            back.Command!.Execute(back.CommandParameter);
            Pump(() => notes.IsGraphOpen, 5);
            True(ReferenceEquals(vm, notes.Graph), "the same graph");
            Pump(() => true);
            Eq(camera, surface.Camera, "same zoom and place");
            True(surface.IsFlashing, "the note rings once");
            ClickNode683j(window, surface, id);
            Pump(() => notes.Detail is { Loading: false }, 10);
            Press(window, Avalonia.Input.Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
            Pump(() => notes.IsGraphOpen, 5);
            True(ReferenceEquals(vm, notes.Graph), "Alt+← back to the graph");
            ClickNode683j(window, surface, id);
            Pump(() => notes.Detail is { Loading: false }, 10);
            var side = main.TranslatePoint(new Point(main.Bounds.Width / 2, main.Bounds.Height / 2), window)!.Value;
            window.MouseDown(side, MouseButton.XButton1, RawInputModifiers.None);
            window.MouseUp(side, MouseButton.XButton1, RawInputModifiers.None);
            Pump(() => notes.IsGraphOpen, 5);
            True(ReferenceEquals(vm, notes.Graph), "the mouse's back button back to the graph");
            notes.CloseGraph();
            Pump(() => notes.IsGridOpen, 5);
            notes.OpenCardCommand.Execute(notes.VisibleCards.First(c => c.Title == "Note 1"));
            Pump(() => notes.Detail is { Loading: false }, 10);
            notes.CloseDetailCommand.Execute(null);
            Pump(() => true);
            True(notes.IsGridOpen && !notes.IsGraphOpen, "from 所有筆記 back to 所有筆記");
        }
        finally { window.Close(); }
    }

    /// <summary>T804 (J8): the right-click menu; 改名 through the box (the link in the other note follows); 加連結到…
    /// adds [[title]] at the end of the note; a taken title is refused and nothing is written.</summary>
    private static void T804GraphMenuRenameLink()
    {
        var (window, main, notes, gv, surface, vm) = OpenGraph683j("t804");
        try
        {
            var id = Id683j(notes, "Note 2");
            var menu = gv.ShowMenu(id, new Point(10, 10))!;
            string names = string.Join(",", menu.Items.OfType<MenuItem>().Select(m => m.Name));
            Eq("MenuOpen,MenuOpenWindow,MenuNear1,MenuNear2,MenuRename,MenuLink,MenuColor,MenuHide", names, "menu lines");
            menu.Close();
            gv.ShowRename(id);
            Pump(() => gv.EditBox is not null);
            var text = gv.EditBox!.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "GraphRenameText");
            text.Text = "Note 3";
            Click(gv.EditBox!.GetVisualDescendants().OfType<Button>().First(b => b.Name == "GraphRenameOk"));
            Pump(() => vm.EditMessage.Length > 0, 10);
            True(vm.EditMessage.Contains("Note 3", StringComparison.Ordinal) && ReferenceEquals(vm, notes.Graph), "a taken title is refused: " + vm.EditMessage);
            text.Text = "Renamed note";
            Click(gv.EditBox!.GetVisualDescendants().OfType<Button>().First(b => b.Name == "GraphRenameOk"));
            Pump(() => !ReferenceEquals(vm, notes.Graph) && notes.Graph is { IsBusy: false }, 20);
            var g2 = notes.Graph!;
            True(notes.Entries.Any(e => e.Title == "Renamed note"), "renamed");
            var linking = notes.Entries.Single(e => e.Title == "Note 1");
            True(FlowTextEditor.Read(linking).FlowTexts[0].Contains("[[Renamed note]]", StringComparison.Ordinal), "the link in Note 1 follows");
            True(gv.EditBox is null, "the box closed");
            var source = Id683j(notes, "Top note");
            var target = Id683j(notes, "Note 4");
            Pump(() => ReferenceEquals(gv.DataContext, g2));
            gv.ShowLink(source);
            Pump(() => gv.EditBox is not null);
            var search = gv.EditBox!.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == GraphView.LinkSearchName);
            search.Text = "Note 4";
            Pump(() => true);
            var list = gv.EditBox!.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == GraphView.LinkListName);
            list.SelectedIndex = 0;
            Pump(() => true);
            Click(gv.EditBox!.GetVisualDescendants().OfType<Button>().First(b => b.Name == GraphView.LinkAddName));
            Pump(() => !ReferenceEquals(g2, notes.Graph) && notes.Graph is { IsBusy: false }, 20);
            var flow = FlowTextEditor.Read(notes.Entries.Single(e => e.Title == "Top note")).FlowTexts[0];
            True(flow.EndsWith("\n[[Note 4]]", StringComparison.Ordinal), "the line was added: " + flow);
            True(notes.Graph!.HoverInfo(target)!.Links.StartsWith("2 篇", StringComparison.Ordinal), "Note 4 has one more link: " + notes.Graph.HoverInfo(target)!.Links);
        }
        finally { window.Close(); }
    }

    /// <summary>T805 (J8 在新視窗開啟): the note opens in a window of its own, for reading; 返回 closes that window.</summary>
    private static void T805GraphNoteWindow()
    {
        var (window, main, notes, gv, surface, vm) = OpenGraph683j("t805");
        try
        {
            var id = Id683j(notes, "Note 1");
            var menu = gv.ShowMenu(id, new Point(10, 10))!;
            var line = menu.Items.OfType<MenuItem>().First(m => m.Name == "MenuOpenWindow");
            menu.Close();
            line.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var extra = Pump683jWindow();
            var page = extra.GetVisualDescendants().OfType<NoteDetailView>().First();
            var detail = (NoteDetailViewModel)page.DataContext!;
            Pump(() => !detail.Loading, 10);
            True(detail.IsWindowCopy && !detail.CanEdit, "for reading");
            Eq(id, detail.Entry.DocumentId, "that note");
            True(notes.IsGraphOpen, "the graph stays in the main window");
            detail.BackCommand.Execute(null);
            Pump(() => !extra.IsVisible, 5);
            True(!extra.IsVisible, "返回 closed the window");
        }
        finally { window.Close(); }
    }

    private static Window Pump683jWindow()
    {
        var view = s_view683j!;
        Pump(() => view.OtherWindows.Any(w => w.GetVisualDescendants().OfType<NoteDetailView>().Any()), 5);
        return view.OtherWindows.First(w => w.GetVisualDescendants().OfType<NoteDetailView>().Any());
    }
}
