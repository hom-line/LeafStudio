using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.UI;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Notes.UI.Views;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Design;
using N = DuplexScanPDF.Notes.UI.Views.NotesNames;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.10 R5 T89-T93: the notes centre in the flow layout (contract `NotesNames`, dispatch
/// `_handoff/S4_10_R5_CODEX_DISPATCH_zh_TW.md`). Written by Claude before the screens; the implementing branches do not
/// change these.</summary>
internal static partial class Program
{
    private static (Window Window, ShellViewModel Vm, MainView Main, AllNotesViewModel Notes, string Root, string Second) OpenR5Notes(
        string tag, int count = 3, string theme = ShellSettings.ThemeLight, string animations = ShellSettings.AnimationsOff)
    {
        string root = NewDir(tag), second = NewDir(tag + "-second");
        for (int i = 1; i <= count; i++) SaveNote(root, $"筆記 {i}", $"內容 {i}");
        SaveNote(second, "第二個資料夾的筆記", "內容");
        var (window, vm, view) = Open(Services(NotesEnv([root, second], out _), NewDir(tag + "-shell")));
        vm.Prefs.Animations = animations;
        vm.Prefs.Theme = theme;
        vm.Navigate("notes");
        var notes = vm.Notes!;
        Pump(() => !notes.IsLoading && notes.Entries.Count == count + 1);
        var main = view.CurrentPage as MainView ?? view.CurrentPage!.GetVisualDescendants().OfType<MainView>().First();
        Pump(() => true);
        return (window, vm, main, notes, root, second);
    }

    /// <summary>The one visible control called <paramref name="name"/> (screens may each carry their own copy).</summary>
    private static T Shown<T>(Control root, string name) where T : Control
    {
        var all = root.GetVisualDescendants().OfType<T>().Where(c => c.Name == name && c.IsEffectivelyVisible).ToList();
        True(all.Count == 1, $"one visible {typeof(T).Name} {name} ({all.Count})");
        return all[0];
    }

    /// <summary>Exactly one view-pill group is visible, the three pills are inside it and <paramref name="checkedName"/>
    /// is the checked one.</summary>
    private static void OnePillGroup(MainView main, string checkedName, string what)
    {
        var pills = Shown<Control>(main, N.ViewPills);
        foreach (string name in N.ViewItems)
        {
            var r = Shown<RadioButton>(main, name);
            True(r.GetVisualAncestors().Contains(pills), $"{what}: {name} in the visible view pills");
            Eq(name == checkedName, r.IsChecked == true, $"{what}: {name} checked");
        }
    }

    /// <summary>Emoji and text-symbol icons (☰ 🔍 ⋮ ⇪ 🎙 ← ◎ ▭ ✎ ✕ ＋ ↶ ↷ ⚙ ▦ 🔗): arrows, technical and geometric
    /// symbols, dingbats (U+2190-U+2BFF), the full-width plus and everything from U+1F000.</summary>
    private static bool IsSymbolIcon(Rune r) => r.Value is >= 0x2190 and <= 0x2BFF or 0xFF0B or >= 0x1F000;

    /// <summary>No visible text on <paramref name="root"/> uses an emoji or text-symbol icon.</summary>
    private static void NoSymbolIcons(Control root, string what)
    {
        var bad = root.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible && t.Bounds.Width > 0 && t.Text is { Length: > 0 } s && s.EnumerateRunes().Any(IsSymbolIcon))
            .Select(t => t.Text).Distinct().ToList();
        True(bad.Count == 0, $"{what}: no emoji or symbol icons ({string.Join(" | ", bad)})");
    }

    private static Color? SolidBackground(Visual v) => (v switch
    {
        Border b => b.Background,
        Panel p => p.Background,
        ContentPresenter cp => cp.Background,
        TemplatedControl t => t.Background,
        _ => null,
    }) is ISolidColorBrush { Color.A: >= 200 } s ? s.Color : null;

    /// <summary>Every visible, enabled text reads against the nearest solid background behind it (contrast at least
    /// 3:1, as the Leaf accent pairs); in dark no light box (a white dialog as S4.3a had) outside the drawing
    /// surfaces and page pictures.</summary>
    private static void Readable(Control root, bool dark, string what)
    {
        int texts = 0;
        foreach (var t in root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.IsEffectivelyEnabled && t.Bounds.Width > 0 && t.Text is { Length: > 0 }))
        {
            if (t.Foreground is not ISolidColorBrush fg) continue;
            Color? back = t.GetVisualAncestors().Select(SolidBackground).FirstOrDefault(c => c is not null);
            if (back is null) continue;
            texts++;
            double c = LeafColors.Contrast(fg.Color, back.Value);
            True(c >= 3.0, $"{what}: \"{t.Text}\" readable ({c:0.0}:1, {fg.Color} on {back})");
        }
        True(texts > 0, what + ": texts checked");
        if (!dark) return;
        foreach (var v in root.GetVisualDescendants().OfType<Control>().Where(v => v.IsEffectivelyVisible && v.Bounds.Width > 0))
        {
            if (v.GetSelfAndVisualAncestors().Any(a => a.GetType().Namespace == "DuplexScanPDF.Notes.UI.Controls")) continue;
            if (SolidBackground(v) is { } c)
                True(LeafColors.Contrast(c, Colors.Black) <= 13, $"{what}: no light box in dark ({v.GetType().Name} {v.Name} {c})");
        }
    }

    /// <summary>A real click at the middle of <paramref name="c"/> would reach it (nothing on top of it).</summary>
    private static void Hittable(Window w, Control c, string what)
    {
        var p = c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), w);
        var hit = p is { } at ? w.InputHitTest(at) as Visual : null;
        True(hit is not null && (ReferenceEquals(hit, c) || hit.GetVisualAncestors().Contains(c)), $"{what}: a click reaches it");
    }

    private static void InsideWidth(Control root, IEnumerable<Control> controls, string what)
    {
        foreach (var c in controls.Where(c => c.IsEffectivelyVisible))
        {
            var box = BoxIn(c, root);
            True(box.X >= -1 && box.Right <= root.Bounds.Width + 1, $"{what}: {c.Name ?? c.GetType().Name} inside {root.Bounds.Width:0} px ({box})");
        }
    }

    /// <summary>T89: 所有筆記 in the flow layout. The old names are kept and the new ones exist with their types; one
    /// header row (no ☰ side menu, no second title bar) with title, count, 匯入 PDF (primary Leaf button), search
    /// (icon Leaf button) and the view pills; filter chips under it, the cards, the two-segment rail at the bottom
    /// with the view icon on its first chip and each setting in its segment; no emoji or symbol icon; the view pills
    /// switch 所有筆記 / 關係圖 / 白板 by real clicks and show on all three; real Tab walks the header and the filters
    /// and reaches the rail; at 1024 px wide nothing leaves the page, with each segment open too.</summary>
    private static void T89NotesLayout()
    {
        var (window, vm, main, notes, _, _) = OpenR5Notes("notes89");
        try
        {
            foreach (var (name, type) in new (string, Type)[]
            {
                (N.Header, typeof(Control)), (N.Title, typeof(TextBlock)), (N.Count, typeof(TextBlock)), (N.ImportPdf, typeof(LeafButton)),
                (N.SearchToggle, typeof(LeafButton)), (N.SearchBox, typeof(TextBox)), (N.ViewPills, typeof(Control)), (N.ViewAll, typeof(RadioButton)),
                (N.ViewGraph, typeof(RadioButton)), (N.ViewBoards, typeof(RadioButton)), (N.FilterAll, typeof(ToggleButton)),
                (N.FilterRecording, typeof(ToggleButton)), (N.FilterPdf, typeof(ToggleButton)), (N.FilterRecent, typeof(ToggleButton)),
                (N.Rail, typeof(ActionRail)), (N.ViewIcon, typeof(ViewStateIcon)), (N.CardRows, typeof(ItemsControl)),
            })
                True(type.IsInstanceOfType(Named<Control>(main, name)), $"{name} is a {type.Name}");
            True(!main.GetVisualDescendants().OfType<SplitView>().Any(), "no ☰ side menu");
            True(!main.GetVisualDescendants().OfType<Control>().Any(c => c.IsEffectivelyVisible && AutomationProperties.GetName(c) is "選單" or "更多"), "no menu or more button");

            var header = Shown<Control>(main, N.Header);
            foreach (string name in new[] { N.Title, N.Count, N.ImportPdf, N.SearchToggle, N.ViewPills })
                True(Named<Control>(main, name).GetVisualAncestors().Contains(header), name + " in the header row");
            foreach (string name in N.ViewItems)
                True(Named<Control>(main, name).GetVisualAncestors().Contains(Named<Control>(main, N.ViewPills)), name + " in the view pills");
            Eq(notes.Heading, Named<TextBlock>(main, N.Title).Text, "title");
            True(BoxIn(header, main).Y <= 24, "the header is the first row of the page");
            var filters = N.FilterItems.Select(n => Named<Control>(main, n)).ToList();
            var rail = Named<ActionRail>(main, N.Rail);
            var cards = Named<Control>(main, N.CardRows);
            True(filters.All(f => BoxIn(f, main).Y >= BoxIn(header, main).Bottom - 1), "filters under the header");
            True(BoxIn(cards, main).Y >= filters.Max(f => BoxIn(f, main).Bottom) - 1, "cards under the filters");
            True(BoxIn(rail, main).Y >= BoxIn(header, main).Bottom && BoxIn(rail, main).Bottom <= main.Bounds.Height + 0.5, "the rail at the bottom, inside the page");
            True(BoxIn(rail, main).Bottom >= main.Bounds.Height - 80, "the rail at the bottom edge");

            Eq(2, rail.Segments.Count, "two rail segments");
            True(Named<ViewStateIcon>(main, N.ViewIcon).GetVisualAncestors().Contains(rail.Chip(N.RailView)), "view icon on the view chip");
            foreach (var (name, segment) in N.SegmentOf)
            {
                rail.Expand(segment);
                Pump(() => true);
                var c = Named<Control>(main, name);
                True(c.GetVisualAncestors().Contains(rail) && c.IsEffectivelyVisible, $"{name} shown in rail segment {segment}");
            }
            rail.Expand(N.RailView);
            Pump(() => true);
            foreach (string name in new[] { N.LayoutCards, N.LayoutList, N.SortModified, N.SortTitle })
                True(Named<Control>(main, name) is RadioButton, name + " is a pill");
            LeafButtons(main, [N.Rescan], "");
            rail.Expand(N.RailFolders);
            Pump(() => true);
            True(Named<Control>(main, N.AddRoot) is LeafButton, "add folder is a Leaf button");
            True(Named<Control>(main, N.RootMessage) is TextBlock, "root message kept");
            for (int i = 0; i < notes.Roots.Count; i++)
            {
                var remove = Named<Control>(main, N.RemoveRootPrefix + i);
                True(remove is Button && ToolTip.GetTip(remove) is string tip && tip.Contains("不會刪除", StringComparison.Ordinal), $"remove folder {i}: a button saying nothing is deleted");
            }
            rail.Collapse();
            Pump(() => !rail.TimerRunning, 5);

            LeafButtons(main, [N.ImportPdf, N.SearchToggle], N.ImportPdf);
            NoSymbolIcons(main, "所有筆記");

            // the view pills by real clicks, shown on all three screens
            MouseClick(window, Shown<RadioButton>(main, N.ViewGraph));
            Pump(() => notes.IsGraphOpen);
            OnePillGroup(main, N.ViewGraph, "graph");
            MouseClick(window, Shown<RadioButton>(main, N.ViewBoards));
            Pump(() => notes.IsBoardsOpen);
            OnePillGroup(main, N.ViewBoards, "boards");
            True(!notes.IsGraphOpen, "the graph closed");
            MouseClick(window, Shown<RadioButton>(main, N.ViewAll));
            Pump(() => notes.IsGridOpen);
            OnePillGroup(main, N.ViewAll, "all notes");

            TabToRail(window, main, rail, [N.ImportPdf, N.SearchToggle, N.ViewAll, N.FilterAll, N.FilterRecording, N.FilterPdf, N.FilterRecent]);
            FitsAt(window, main, rail, 1024, header, Named<Control>(main, N.ViewPills), Named<Control>(main, N.FilterRecent));
        }
        finally { Close(window, vm); }
    }

    /// <summary>T90: 所有筆記's rail and header by real clicks. The view segment's pills switch cards / list and the
    /// order (the view model, the view icon and the segment's status follow); rescan finds a note written meanwhile;
    /// the folder segment says how many folders, removes one (the folder and its notes stay on disk) and adds one
    /// (a folder already listed shows the message); the filter chips filter; the search button opens the search box
    /// with the focus in it, typing searches, Esc closes it.</summary>
    private static void T90NotesRail()
    {
        var (window, vm, main, notes, root, second) = OpenR5Notes("notes90");
        try
        {
            var rail = Named<ActionRail>(main, N.Rail);
            var icon = Named<ViewStateIcon>(main, N.ViewIcon);
            string Status(int i) => rail.Segments[i].Status();
            bool Says(int i, params string[] keys) => keys.All(k => Status(i).Contains(k, StringComparison.Ordinal));
            True(Says(N.RailView, "卡片", "修改時間"), "view status: " + Status(N.RailView));
            Eq(NotesLayout.Cards, icon.Layout, "icon: cards");

            MouseClick(window, rail.Chip(N.RailView));
            Eq(N.RailView, rail.ExpandedIndex, "a click opens the view segment");
            MouseClick(window, Named<RadioButton>(main, N.LayoutList));
            Pump(() => notes.IsListMode, 5);
            Eq(NotesLayout.List, icon.Layout, "list: icon");
            True(Says(N.RailView, "清單"), "list: status " + Status(N.RailView));
            MouseClick(window, Named<RadioButton>(main, N.SortTitle));
            Pump(() => notes.SortText == "標題", 5);
            Eq(NotesOrder.Title, icon.Order, "title order: icon");
            True(Says(N.RailView, "標題"), "title order: status " + Status(N.RailView));
            var titles = notes.VisibleCards.Select(c => c.Title).ToList();
            Eq(string.Join("|", titles.Order(StringComparer.CurrentCulture)), string.Join("|", titles), "sorted by title");
            MouseClick(window, Named<RadioButton>(main, N.LayoutCards));
            MouseClick(window, Named<RadioButton>(main, N.SortModified));
            Pump(() => !notes.IsListMode && notes.SortText == "修改時間", 5);
            Eq((NotesLayout.Cards, NotesOrder.Modified), (icon.Layout, icon.Order), "back to cards by date: icon");

            int before = notes.Entries.Count;
            SaveNote(root, "重新掃描找到的筆記", "新的");
            MouseClick(window, Named<Button>(main, N.Rescan));
            Pump(() => !notes.IsLoading && notes.Entries.Count == before + 1, 10);

            True(Says(N.RailFolders, "2 個資料夾"), "folder status: " + Status(N.RailFolders));
            MouseClick(window, rail.Chip(N.RailFolders));
            Eq(N.RailFolders, rail.ExpandedIndex, "a click opens the folder segment");
            int at = notes.Roots.ToList().FindIndex(r => string.Equals(r, second, StringComparison.OrdinalIgnoreCase));
            True(at >= 0, "second folder listed");
            MouseClick(window, Named<Button>(main, N.RemoveRootPrefix + at));
            Pump(() => notes.Roots.Count == 1 && !notes.IsLoading, 10);
            True(Directory.Exists(second) && File.Exists(Path.Combine(second, "第二個資料夾的筆記.tnote")), "removing keeps the folder and its notes");
            True(Says(N.RailFolders, "1 個資料夾"), "folder status after removing: " + Status(N.RailFolders));
            main.PickFolder = () => Task.FromResult<string?>(second);
            MouseClick(window, Named<Button>(main, N.AddRoot));
            Pump(() => notes.Roots.Count == 2 && !notes.IsLoading, 10);
            True(Says(N.RailFolders, "2 個資料夾"), "folder status after adding: " + Status(N.RailFolders));
            MouseClick(window, Named<Button>(main, N.AddRoot));
            var message = Named<TextBlock>(main, N.RootMessage);
            Pump(() => message.IsEffectivelyVisible && message.Text is { Length: > 0 }, 5);
            Eq(2, notes.Roots.Count, "a folder already listed is not added twice");
            rail.Collapse();
            Pump(() => !rail.TimerRunning, 5);

            MouseClick(window, Named<ToggleButton>(main, N.FilterPdf));
            Pump(() => notes.FilterPdf, 5);
            True(Named<ToggleButton>(main, N.FilterPdf).IsChecked == true, "PDF chip checked");
            MouseClick(window, Named<ToggleButton>(main, N.FilterAll));
            Pump(() => notes.FilterAll, 5);

            MouseClick(window, Named<Button>(main, N.SearchToggle));
            var box = Named<TextBox>(main, N.SearchBox);
            Pump(() => notes.IsSearchOpen && box.IsEffectivelyVisible, 5);
            Eq(box, Focused(window), "the focus goes into the search box");
            box.Text = "筆記 2";
            Pump(() => notes.VisibleCards.Count == 1 && notes.VisibleCards[0].Title == "筆記 2", 10);
            Press(window, Avalonia.Input.Key.Escape, PhysicalKey.Escape);
            Pump(() => !notes.IsSearchOpen && !box.IsEffectivelyVisible, 5);
        }
        finally { Close(window, vm); }
    }

    /// <summary>Opens each of the other five screens and returns its view (the root of its controls).</summary>
    private static Control OpenScreen(MainView main, AllNotesViewModel notes, string screen)
    {
        switch (screen)
        {
            case "detail":
                notes.OpenCardCommand.Execute(notes.VisibleCards.First(c => c.Title == "筆記 1"));
                Pump(() => notes.Detail is { Loading: false });
                return main.GetVisualDescendants().OfType<NoteDetailView>().First();
            case "boards":
                notes.OpenBoardsCommand.Execute(null);
                Pump(() => notes.IsBoardsOpen);
                return main.GetVisualDescendants().OfType<BoardListView>().First();
            case "canvas":
                notes.OpenBoardsCommand.Execute(null);
                Pump(() => notes.IsBoardsOpen && notes.Boards is not null);
                notes.Boards!.NewTitle = "R5 白板";
                Wait(notes.Boards.CreateAsync());
                Pump(() => notes.IsCanvasOpen);
                return main.GetVisualDescendants().OfType<CanvasView>().First();
            case "graph":
                notes.OpenGraphCommand.Execute(null);
                Pump(() => notes.IsGraphOpen && notes.Graph is not null);
                return main.GetVisualDescendants().OfType<GraphView>().First();
            default:
                notes.ImportPdfCommand.Execute(null);
                Pump(() => notes.IsImportOpen);
                return main.GetVisualDescendants().OfType<PdfImportView>().First();
        }
    }

    private static readonly string[] R5Screens = ["detail", "boards", "canvas", "graph", "import"];

    /// <summary>T91: the other five screens. The note, board and PDF import screens have the common header (back icon
    /// button 回到所有筆記, tool pill) and the back button returns to 所有筆記; the board list and the graph show the
    /// view pills; the note screen's tools (編輯文字、在關係圖中查看; 取消 secondary and 存檔 primary while editing); every
    /// board tool is an icon Leaf button a real click reaches, add text / undo work by real clicks and align opens its
    /// four ways; the graph's scope and filters live in one rail segment with the scope icon following real clicks;
    /// 變成新筆記 primary and 取消 secondary on the import screen; no emoji or symbol icon; text readable in light and
    /// dark, no light box in dark; at 1024 px wide the header and tools stay inside.</summary>
    private static void T91NotesScreens()
    {
        foreach (string theme in new[] { ShellSettings.ThemeLight, ShellSettings.ThemeDark })
        {
            var (window, vm, main, notes, _, _) = OpenR5Notes("notes91-" + theme, theme: theme);
            try
            {
                bool dark = theme == ShellSettings.ThemeDark;
                foreach (string screen in R5Screens)
                {
                    string what = $"{screen} ({theme})";
                    var view = OpenScreen(main, notes, screen);
                    Pump(() => true);
                    NoSymbolIcons(view, what);
                    Readable(view, dark, what);
                    string? prefix = screen switch { "detail" => N.DetailPrefix, "canvas" => N.CanvasPrefix, "import" => N.ImportPrefix, _ => null };
                    var header = new List<Control>();
                    if (prefix is not null)
                    {
                        var h = Named<Control>(view, N.HeaderOf(prefix));
                        var back = Named<Control>(view, N.BackOf(prefix));
                        var tools = Named<Control>(view, N.ToolsOf(prefix));
                        True(back.GetVisualAncestors().Contains(h) && tools.GetVisualAncestors().Contains(h), what + ": back and tools in the header");
                        True(back is LeafButton { Kind: LeafButtonKind.Icon } && ToolTip.GetTip(back) is "回到所有筆記"
                             && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(back)), what + ": back is an icon Leaf button 回到所有筆記");
                        True(BoxIn(back, view).X <= BoxIn(tools, view).X, what + ": back on the left");
                        header.AddRange([h, back, tools]);
                    }
                    else
                    {
                        OnePillGroup(main, screen == "graph" ? N.ViewGraph : N.ViewBoards, what);
                    }

                    if (!dark) ScreenDetails(window, main, notes, view, screen);

                    window.Width = 1024;
                    Pump(() => true);
                    InsideWidth(view, header.Concat(header.SelectMany(c => c.GetVisualDescendants().OfType<Button>())), what + " at 1024 px");
                    window.Width = 1280;
                    Pump(() => true);

                    if (prefix is not null)
                    {
                        MouseClick(window, Named<Control>(view, N.BackOf(prefix)));
                        if (screen == "canvas") Pump(() => notes.IsBoardsOpen || notes.IsGridOpen, 10);
                        else Pump(() => notes.IsGridOpen, 10);
                        True(screen == "canvas" ? notes.IsBoardsOpen || notes.IsGridOpen : notes.IsGridOpen, what + ": back returns");
                    }
                    if (!notes.IsGridOpen) MouseClick(window, Shown<RadioButton>(main, N.ViewAll));
                    Pump(() => notes.IsGridOpen, 10);
                }
            }
            finally { Close(window, vm); }
        }
    }

    private static void ScreenDetails(Window window, MainView main, AllNotesViewModel notes, Control view, string screen)
    {
        switch (screen)
        {
            case "detail":
            {
                var d = notes.Detail!;
                var tools = Named<Control>(view, N.ToolsOf(N.DetailPrefix));
                foreach (string name in new[] { N.Edit, N.ShowInGraph })
                    True(Named<Control>(view, name) is LeafButton && Named<Control>(view, name).GetVisualAncestors().Contains(tools), name + " in the note's tool pill");
                MouseClick(window, Named<Button>(view, N.Edit));
                Pump(() => d.IsEditing && !d.IsEditLoading, 10);
                True(Named<Control>(view, N.CancelEdit) is LeafButton { Kind: LeafButtonKind.Secondary }, "取消 is secondary");
                True(Named<Control>(view, N.SaveNote) is LeafButton { Kind: LeafButtonKind.Primary }, "存檔 is primary");
                NoSymbolIcons(view, "note while editing");
                MouseClick(window, Named<Button>(view, N.CancelEdit));
                Pump(() => !d.IsEditing, 10);
                True(Named<Control>(view, N.SidePanel) is not null && Named<Control>(view, N.RenameDialog) is not null, "links column and rename dialog kept");
                break;
            }
            case "canvas":
            {
                var c = notes.Canvas!;
                var tools = Named<Control>(view, N.ToolsOf(N.CanvasPrefix));
                foreach (string name in N.CanvasTools)
                    True(Named<Control>(view, name).GetVisualAncestors().Contains(tools), name + " in the board's tool pill");
                // a disabled button takes no clicks (undo on an empty board); each tool is checked once it is enabled
                var reached = new HashSet<string>();
                void Reach()
                {
                    foreach (string name in N.CanvasTools.Where(n => !reached.Contains(n)))
                    {
                        var b = Named<Control>(view, name);
                        if (!b.IsEffectivelyEnabled) continue;
                        Hittable(window, b, name);
                        reached.Add(name);
                    }
                }
                Reach();
                LeafButtons(view, N.CanvasTools.Append(N.ExportCanvas), "");
                True(Named<Control>(view, N.SaveBoard) is LeafButton { Kind: LeafButtonKind.Primary }, "存檔 is primary");
                int nodes = c.Session.Document.Nodes.Count;
                MouseClick(window, Named<Button>(view, N.AddText));
                Pump(() => c.Session.Document.Nodes.Count == nodes + 1, 5);
                MouseClick(window, Named<Button>(view, N.Undo));
                Pump(() => c.Session.Document.Nodes.Count == nodes, 5);
                Reach();
                MouseClick(window, Named<Button>(view, N.Redo));
                Pump(() => c.Session.Document.Nodes.Count == nodes + 1, 5);
                MouseClick(window, Named<Button>(view, N.AddNote));
                Pump(() => c.IsNotePickerOpen, 5);
                c.IsNotePickerOpen = false;
                MouseClick(window, Named<Button>(view, N.AddPage));
                Pump(() => c.IsPdfPickerOpen, 5);
                c.IsPdfPickerOpen = false;
                Pump(() => true);
                // a second text card, both selected: align left from the flyout, group, then delete everything
                MouseClick(window, Named<Button>(view, N.AddText));
                Pump(() => c.Session.Document.Nodes.Count == nodes + 2, 5);
                c.SelectAll();
                Pump(() => true);
                Reach();
                Eq(string.Join(",", N.CanvasTools), string.Join(",", N.CanvasTools.Where(reached.Contains)), "a real click reaches every board tool once it is enabled");
                var align = Named<Button>(view, N.Align);
                True(align.Flyout is Flyout { Content: Control }, "align carries a flyout");
                var flyout = (Flyout)align.Flyout!;
                MouseClick(window, align);
                Pump(() => flyout.IsOpen, 5);
                var ways = N.AlignWays.Select(w => ((Control)flyout.Content!).GetSelfAndLogicalDescendants().OfType<Button>().FirstOrDefault(b => b.Name == N.AlignPrefix + w)).ToList();
                True(ways.All(b => b is not null), "align opens its four ways");
                // each way runs AlignCommand with its own parameter, as the four old buttons did
                for (int i = 0; i < ways.Count; i++)
                {
                    var w = ways[i]!;
                    bool wired = (w.Command is { } cmd && ReferenceEquals(cmd, c.AlignCommand) && Equals(w.CommandParameter, N.AlignWays[i]))
                                 || w.Command is null;
                    True(wired, $"align {N.AlignWays[i]} runs the align command with {N.AlignWays[i]}");
                }
                if (ways[0]!.Command is { } left) left.Execute(ways[0]!.CommandParameter);
                else Click(ways[0]!);
                Pump(() => true);
                flyout.Hide();
                Pump(() => !flyout.IsOpen, 5);
                True(c.Session.Document.Nodes.Skip(nodes).Select(n => n.X).Distinct().Count() == 1, "align left lines the cards up");
                int before = c.Session.Document.Nodes.Count;
                MouseClick(window, Named<Button>(view, N.Group));
                Pump(() => c.Session.Document.Nodes.Count == before + 1, 5);
                c.SelectAll();
                Pump(() => true);
                MouseClick(window, Named<Button>(view, N.Delete));
                Pump(() => c.Session.Document.Nodes.Count == 0, 5);
                // save by the primary button, so going back does not ask
                MouseClick(window, Named<Button>(view, N.SaveBoard));
                Pump(() => !c.Session.IsDirty, 10);
                var surface = Named<Control>(view, N.Surface);
                True(surface.Bounds.Height >= view.Bounds.Height - 160, $"the board fills the screen ({surface.Bounds.Height:0} of {view.Bounds.Height:0} px)");
                break;
            }
            case "graph":
            {
                var g = notes.Graph!;
                var rail = Named<ActionRail>(view, N.GraphRail);
                var icon = Named<GraphScopeIcon>(view, N.GraphIcon);
                Eq(1, rail.Segments.Count, "one graph segment");
                True(icon.GetVisualAncestors().Contains(rail.Chip(0)), "scope icon on the chip");
                MouseClick(window, rail.Chip(0));
                Eq(0, rail.ExpandedIndex, "a click opens the scope segment");
                foreach (string name in new[] { N.ScopeAll, N.ScopeNear1, N.ScopeNear2 })
                    True(Named<Control>(view, name) is RadioButton r && r.GetVisualAncestors().Contains(rail), name + " pill in the segment");
                foreach (string name in new[] { N.RecordingOnly, N.OrphansOnly })
                    True(Named<Control>(view, name) is CheckBox x && x.GetVisualAncestors().Contains(rail), name + " box in the segment");
                MouseClick(window, Named<CheckBox>(view, N.OrphansOnly));
                Pump(() => g.OrphansOnly, 5);
                True(icon.OrphansOnly, "orphans: icon");
                MouseClick(window, Named<CheckBox>(view, N.OrphansOnly));
                Pump(() => !g.OrphansOnly, 5);
                MouseClick(window, Named<CheckBox>(view, N.RecordingOnly));
                Pump(() => g.RecordingOnly, 5);
                True(icon.RecordingOnly, "recordings: icon");
                MouseClick(window, Named<CheckBox>(view, N.RecordingOnly));
                Pump(() => !g.RecordingOnly, 5);
                Eq(GraphScope.All, icon.Scope, "all notes: icon");
                rail.Collapse();
                Pump(() => !rail.TimerRunning, 5);
                // from a note: 1 step around it, then 2 steps and back to all by real clicks
                g.BackCommand.Execute(null);
                Pump(() => notes.IsGridOpen);
                notes.OpenCardCommand.Execute(notes.VisibleCards.First(c => c.Title == "筆記 1"));
                Pump(() => notes.Detail is { Loading: false });
                notes.Detail!.ShowInGraphCommand.Execute(null);
                Pump(() => notes.IsGraphOpen && notes.Graph is { IsDepth1: true });
                var gv = main.GetVisualDescendants().OfType<GraphView>().First();
                var g2 = notes.Graph!;
                var icon2 = Named<GraphScopeIcon>(gv, N.GraphIcon);
                Pump(() => icon2.Scope == GraphScope.Near1, 5);
                var rail2 = Named<ActionRail>(gv, N.GraphRail);
                MouseClick(window, rail2.Chip(0));
                MouseClick(window, Named<RadioButton>(gv, N.ScopeNear2));
                Pump(() => g2.IsDepth2, 5);
                Eq(GraphScope.Near2, icon2.Scope, "2 steps: icon");
                MouseClick(window, Named<RadioButton>(gv, N.ScopeAll));
                Pump(() => g2.IsAllMode, 5);
                Eq(GraphScope.All, icon2.Scope, "all: icon");
                rail2.Collapse();
                Pump(() => !rail2.TimerRunning, 5);
                break;
            }
            case "import":
                True(Named<Control>(view, N.ImportNote) is LeafButton { Kind: LeafButtonKind.Primary }, "變成新筆記 is primary");
                True(Named<Control>(view, N.ImportCancel) is LeafButton { Kind: LeafButtonKind.Secondary }, "取消 is secondary");
                break;
            case "boards":
                True(Named<Control>(view, N.NewBoard) is LeafButton { Kind: LeafButtonKind.Primary }, "新白板 is primary");
                break;
        }
    }

    /// <summary>T92: the stand-alone notes program uses the Leaf colours and the Fluent accent of the shell, follows the
    /// shell's appearance choice (light, dark, follow Windows) and its animation choice, and never writes the shell's
    /// settings file.</summary>
    private static void T92NotesProgram()
    {
        var before = App.ShellSettings;
        var reduced = App.ReducedMotion;
        try
        {
            foreach (var (choice, variant) in new[] { (ShellSettings.ThemeLight, ThemeVariant.Light), (ShellSettings.ThemeDark, ThemeVariant.Dark), (ShellSettings.ThemeSystem, ThemeVariant.Default) })
            {
                string dir = NewDir("notes92");
                var settings = new ShellSettings { DataDirectory = dir };
                settings.SaveUiTheme(choice);
                settings.SaveUiAnimations(ShellSettings.AnimationsOff);
                string sha = Sha(settings.SettingsPath);
                var stamp = File.GetLastWriteTimeUtc(settings.SettingsPath);
                App.ShellSettings = settings;
                App.ReducedMotion = () => false;
                var app = new App();
                app.Initialize();
                var prefs = app.ReadPrefs();
                Eq(variant, app.RequestedThemeVariant, "notes program follows the shell's appearance " + choice);
                True(!prefs.AnimationsEnabled, "notes program follows the shell's animation choice " + choice);
                foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
                {
                    foreach (var (nc, leaf) in NcMap)
                    {
                        Eq(LeafColors.For(theme)[leaf], AppColor(app, LeafColors.Key(leaf), theme), $"notes program {LeafColors.Key(leaf)} = Leaf {leaf} ({theme})");
                        Eq(LeafColors.For(theme)[leaf], AppColor(app, nc, theme), $"notes program {nc} = Leaf {leaf} ({theme})");
                    }
                }
                foreach (var (key, hex) in LeafColors.FluentAccent)
                    True(app.TryGetResource(key, ThemeVariant.Light, out var v) && v is Color c && c == Color.Parse(hex), "notes program accent " + key);
                Eq(sha, Sha(settings.SettingsPath), "the shell's settings file unchanged");
                Eq(stamp, File.GetLastWriteTimeUtc(settings.SettingsPath), "the shell's settings file not rewritten");
                Eq(1, Directory.GetFiles(dir).Length, "nothing else written next to it");
            }
        }
        finally
        {
            App.ShellSettings = before;
            App.ReducedMotion = reduced;
        }
    }

    private static Color AppColor(Application app, string key, ThemeVariant theme) =>
        app.TryGetResource(key, theme, out var v) ? v switch { ISolidColorBrush b => b.Color, Color c => c, _ => default } : default;

    /// <summary>T93: the notes centre with interface animation on: opening it (after a first notes view elsewhere),
    /// switching the three views by their pills, opening a note and going back, opening the PDF import, a new board
    /// and the graph, opening both rail segments, switching cards / list, opening the search box and typing: each
    /// action's longest stretch between two rendered frames (as T85) and every UI slice stay under 0.1 s.</summary>
    private static void T93NotesSpeed()
    {
        double before = _maxUiSlice;
        // warm-up: one notes view in another window first (first-time XAML and JIT); the measured one is the shell's
        string warmRoot = NewDir("notes93-warm");
        SaveNote(warmRoot, "暖身", "內容");
        var warmEnv = NotesEnv([warmRoot], out _);
        var (warmView, warmVm) = NotesModule.Create(warmEnv);
        var warmWindow = new Window { Width = 800, Height = 600, Content = warmView };
        warmWindow.Show();
        Pump(() => !warmVm.IsLoading && warmVm.Entries.Count == 1);
        warmWindow.Close();
        Pump(() => true);

        string root = NewDir("notes93");
        for (int i = 1; i <= 60; i++) SaveNote(root, $"速度筆記 {i:00}", $"內容 {i}，[[速度筆記 {(i % 60) + 1:00}]]");
        var (window, vm, view) = Open(Services(NotesEnv([root], out _), NewDir("notes93-shell")));
        try
        {
            vm.Prefs.Animations = ShellSettings.AnimationsOn;
            vm.Prefs.Theme = ShellSettings.ThemeLight;
            Pump(() => true);
            _maxUiSlice = 0;
            var worst = (Seconds: 0.0, What: "");
            var worstWall = (Seconds: 0.0, What: "");
            void Time(string what, Action act)
            {
                // A callback still queued when an action ends belongs to that action alone.
                var frames = new List<long>();
                bool recording = true;
                void NextFrame() => window.RequestAnimationFrame(_ =>
                {
                    if (!recording) return;
                    frames.Add(Stopwatch.GetTimestamp());
                    NextFrame();
                });
                NextFrame();
                long start = Stopwatch.GetTimestamp();
                try { act(); }
                finally { recording = false; }
                long end = Stopwatch.GetTimestamp();
                long last = start, longest = 0;
                foreach (long f in frames.Where(f => f > start && f < end).Append(end))
                {
                    longest = Math.Max(longest, f - last);
                    last = f;
                }
                double s = (double)longest / Stopwatch.Frequency, wall = (double)(end - start) / Stopwatch.Frequency;
                if (s > worst.Seconds) worst = (s, what);
                if (wall > worstWall.Seconds) worstWall = (wall, what);
            }

            Time("open notes", () => { vm.Navigate("notes"); Pump(() => vm.Notes is { IsLoading: false } n && n.Entries.Count == 60, 30); });
            var notes = vm.Notes!;
            var main = view.CurrentPage as MainView ?? view.CurrentPage!.GetVisualDescendants().OfType<MainView>().First();
            Pump(() => true);
            Time("graph pill", () => { MouseClick(window, Shown<RadioButton>(main, N.ViewGraph)); Pump(() => notes.IsGraphOpen && notes.Graph is not null); });
            Time("boards pill", () => { MouseClick(window, Shown<RadioButton>(main, N.ViewBoards)); Pump(() => notes.IsBoardsOpen); });
            Time("all-notes pill", () => { MouseClick(window, Shown<RadioButton>(main, N.ViewAll)); Pump(() => notes.IsGridOpen); });
            Time("open a note", () => { notes.OpenCardCommand.Execute(notes.VisibleCards[0]); Pump(() => notes.Detail is { Loading: false }, 10); });
            Time("back from the note", () => { MouseClick(window, Named<Control>(main.GetVisualDescendants().OfType<NoteDetailView>().First(), N.BackOf(N.DetailPrefix))); Pump(() => notes.IsGridOpen); });
            Time("open PDF import", () => { MouseClick(window, Named<Button>(main, N.ImportPdf)); Pump(() => notes.IsImportOpen); });
            Time("back from the import", () => { MouseClick(window, Named<Control>(main.GetVisualDescendants().OfType<PdfImportView>().First(), N.BackOf(N.ImportPrefix))); Pump(() => notes.IsGridOpen); });
            notes.OpenBoardsCommand.Execute(null);
            Pump(() => notes.IsBoardsOpen && notes.Boards is not null);
            notes.Boards!.NewTitle = "速度白板";
            Time("open a new board", () => { Wait(notes.Boards.CreateAsync()); Pump(() => notes.IsCanvasOpen, 10); });
            Time("back from the board", () => { MouseClick(window, Named<Control>(main.GetVisualDescendants().OfType<CanvasView>().First(), N.BackOf(N.CanvasPrefix))); Pump(() => !notes.IsCanvasOpen, 10); });
            if (!notes.IsGridOpen) { MouseClick(window, Shown<RadioButton>(main, N.ViewAll)); Pump(() => notes.IsGridOpen); }

            var rail = Named<ActionRail>(main, N.Rail);
            var icon = Named<ViewStateIcon>(main, N.ViewIcon);
            // each action's animation (rail opening, icon morph) runs inside its timed stretch
            Time("open view segment", () => { MouseClick(window, rail.Chip(N.RailView)); Pump(() => !rail.TimerRunning, 5); });
            Time("list", () => { MouseClick(window, Named<RadioButton>(main, N.LayoutList)); Pump(() => notes.IsListMode && !icon.TimerRunning, 5); });
            Time("cards", () => { MouseClick(window, Named<RadioButton>(main, N.LayoutCards)); Pump(() => !notes.IsListMode && !icon.TimerRunning, 5); });
            Time("open folder segment", () => { MouseClick(window, rail.Chip(N.RailFolders)); Pump(() => !rail.TimerRunning, 5); });
            rail.Collapse();
            Pump(() => !rail.TimerRunning, 5);
            // until the box is fully shown (its 0.2 s opening done): a fixed wait would time idle stretches with no frames
            var box = Named<TextBox>(main, N.SearchBox);
            bool FullyShown()
            {
                if (!box.IsEffectivelyVisible || box.Bounds.Height <= 0) return false;
                var clip = box.GetVisualAncestors().OfType<Control>().FirstOrDefault(a => a.ClipToBounds);
                return clip is null || BoxIn(box, clip).Bottom <= clip.Bounds.Height + 0.5;
            }
            Time("open search", () => { MouseClick(window, Named<Button>(main, N.SearchToggle)); Pump(() => notes.IsSearchOpen && FullyShown(), 5); });
            Pump(() => true);
            foreach (string text in new[] { "速", "速度", "速度筆", "速度筆記", "速度筆記 1" })
                Time("type " + text, () => { box.Text = text; Pump(() => true); });
            Pump(() => !notes.IsLoading, 10);

            Measurements["t93_worst_action_s"] = Math.Round(worst.Seconds, 3);
            Measurements["t93_worst_action"] = worst.What;
            Measurements["t93_worst_action_wall_s"] = Math.Round(worstWall.Seconds, 3);
            Measurements["t93_max_ui_slice_s"] = Math.Round(_maxUiSlice, 3);
            True(worst.Seconds < 0.1, $"longest stretch between frames {worst.Seconds:0.000}s ({worst.What}) < 0.1 s");
            True(_maxUiSlice < 0.1, $"longest UI slice {_maxUiSlice:0.000}s < 0.1 s");
        }
        finally
        {
            Close(window, vm);
            _maxUiSlice = Math.Max(before, _maxUiSlice);
        }
    }
}
