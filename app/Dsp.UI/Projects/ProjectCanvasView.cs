using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Explorer;
using DuplexScanPDF.Shell.UI.Records;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>Spec _handoff/VW1_CANVAS_SKELETON_SPEC_zh_TW.md (C1-C10 A): the 畫布 tab. <see cref="ProjectCanvasSurface"/> draws the
/// cards; over it 全部顯示, 隱藏連線, 重新排列 and 重新整理; the C5 A question (要收起別的資料夾嗎？) when opening a folder would pass
/// 5,000 cards; under it the card the pointer rests on (name and path) and how many cards there are. Right click on a card
/// (C9 A): 開啟, 在檔案總管中顯示, 複製路徑, 收合／展開, 重新排列這個資料夾, and 從畫布拿掉 for a file that is gone.
/// <para>VW2a (_handoff/VW2_CANVAS_CARDS_SPEC_zh_TW.md, D2-D8 A): 導圖｜縮略圖 and 縮略圖's order (D4), the type filter (D6), the
/// search box (Ctrl+F, D5), the small map at the bottom right (D7), and on the right-click menu 聚焦此資料夾 and 顯示成卡片 (D2).
/// Esc closes the search, then the focus, then the chosen cards.</para></summary>
public sealed partial class ProjectCanvasView : Grid
{
    public static class Names
    {
        public const string View = "ProjectsCanvas", Surface = "ProjectsCanvasSurface", Fit = "ProjectsCanvasFit", Lines = "ProjectsCanvasLines",
            Refresh = "ProjectsCanvasRefresh", Rearrange = "ProjectsCanvasRearrange", Status = "ProjectsCanvasStatus", Hover = "ProjectsCanvasHover",
            Room = "ProjectsCanvasRoom", RoomText = "ProjectsCanvasRoomText", RoomYes = "ProjectsCanvasRoomYes", RoomNo = "ProjectsCanvasRoomNo",
            Menu = "ProjectsCanvasMenu",
            Tree = "ProjectsCanvasTree", GridMode = "ProjectsCanvasGrid", Sort = "ProjectsCanvasSort", Filter = "ProjectsCanvasFilter",
            FilterMenu = "ProjectsCanvasFilterMenu", Find = "ProjectsCanvasFind", FindBox = "ProjectsCanvasFindBox", FindCount = "ProjectsCanvasFindCount",
            FindPrev = "ProjectsCanvasFindPrev", FindNext = "ProjectsCanvasFindNext", FindOpen = "ProjectsCanvasFindOpen", Map = "ProjectsCanvasMap",
            MapToggle = "ProjectsCanvasMapToggle";
        public static string MenuItem(string key) => "ProjectsCanvasMenu_" + key;
        public static string FilterItem(ExplorerFilter f) => "ProjectsCanvasFilter_" + f;
    }

    /// <summary>D6 A: the types in the filter, as in the 檔案總管.</summary>
    public static readonly ExplorerFilter[] FilterTypes =
        [ExplorerFilter.Pdf, ExplorerFilter.Image, ExplorerFilter.Audio, ExplorerFilter.Office, ExplorerFilter.Note, ExplorerFilter.Other];

    private readonly ProjectsViewModel _vm;
    private readonly Func<string, string> _t;
    private readonly ProjectCanvasSurface _surface;
    private readonly ProjectCanvasMap _map;
    private readonly CheckBox _lines, _mapToggle;
    private readonly RadioButton _tree, _grid;
    private readonly ComboBox _sort;
    private readonly LeafButton _filter;
    private readonly Border _room, _find;
    private readonly TextBox _findBox;
    private readonly TextBlock _roomText, _status, _hover, _findCount;
    private CanvasLayout? _shown;
    private Guid _shownOf;
    private bool _syncing;

    public ProjectCanvasView(ProjectsViewModel vm, Func<string, string> text, UiPrefs? prefs, bool english)
    {
        _vm = vm;
        _t = text;
        Name = Names.View;
        RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto");

        _surface = new ProjectCanvasSurface { Name = Names.Surface, MinHeight = 240, Meta = vm.CanvasMeta };
        _surface.Picture = i => _shown is { } l && i >= 0 && i < l.Cards.Count ? vm.CanvasPicture(l.Cards[i]) : null;
        _surface.FirstLines = i => _shown is { } l && i >= 0 && i < l.Cards.Count ? vm.CanvasFirstLines(l.Cards[i]) : null;
        var fit = RecordsUi.Button(Names.Fit, T("projects.canvas.fit"), LeafButtonKind.Secondary, prefs, english, () => _surface.FitAll());
        _lines = RecordsUi.Check(Names.Lines, T("projects.canvas.hide_lines"));
        _lines.IsCheckedChanged += (_, _) => vm.SetCanvasLines(_lines.IsChecked != true);
        var rearrange = RecordsUi.Button(Names.Rearrange, T("projects.canvas.rearrange"), LeafButtonKind.Secondary, prefs, english, () => vm.RearrangeCanvas());
        var refresh = RecordsUi.Button(Names.Refresh, T("projects.canvas.refresh"), LeafButtonKind.Secondary, prefs, english, () => _ = vm.LoadCanvas());

        // D4 A: 導圖｜縮略圖, and 縮略圖's order
        _tree = new RadioButton { Name = Names.Tree, GroupName = "ProjectsCanvasMode", Content = T("projects.canvas.mode.tree"), IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
        _grid = new RadioButton { Name = Names.GridMode, GroupName = "ProjectsCanvasMode", Content = T("projects.canvas.mode.grid"), VerticalAlignment = VerticalAlignment.Center };
        _tree.IsCheckedChanged += (_, _) => { if (!_syncing && _tree.IsChecked == true) vm.SetCanvasGrid(false); };
        _grid.IsCheckedChanged += (_, _) => { if (!_syncing && _grid.IsChecked == true) vm.SetCanvasGrid(true); };
        _sort = new ComboBox { Name = Names.Sort, MinWidth = 110, IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
        foreach (var key in new[] { "name", "date", "kind" }) _sort.Items.Add(new ComboBoxItem { Content = T("projects.canvas.sort." + key), Tag = key });
        _sort.SelectedIndex = 0;
        AutomationProperties.SetName(_sort, T("projects.canvas.sort"));
        _sort.SelectionChanged += (_, _) =>
        {
            if (_syncing || _sort.SelectedItem is not ComboBoxItem { Tag: string k }) return;
            vm.SetCanvasSort(k == "name" ? null : k);
        };

        // D6 A: the type filter
        _filter = RecordsUi.Button(Names.Filter, T("projects.canvas.filter"), LeafButtonKind.Secondary, prefs, english, OpenFilter);
        // D5 A, D7 A
        var findOpen = RecordsUi.Button(Names.FindOpen, T("projects.canvas.find"), LeafButtonKind.Secondary, prefs, english, OpenFind, tip: "Ctrl+F");
        _mapToggle = RecordsUi.Check(Names.MapToggle, T("projects.canvas.map"));
        _mapToggle.IsChecked = true;
        _mapToggle.IsCheckedChanged += (_, _) => { if (!_syncing) vm.SetCanvasMap(_mapToggle.IsChecked == true); };

        var bar = RecordsUi.Wrap(fit, _lines, rearrange, refresh, _tree, _grid, _sort, _filter, findOpen, _mapToggle);
        SetRow(bar, 0);
        Children.Add(bar);

        _roomText = RecordsUi.Label(Names.RoomText, "", LeafMetrics.Small, wrap: true);
        var yes = RecordsUi.Button(Names.RoomYes, T("projects.canvas.room.yes"), LeafButtonKind.Primary, prefs, english, () => _ = vm.AnswerCanvasRoom(true));
        var no = RecordsUi.Button(Names.RoomNo, T("projects.canvas.room.no"), LeafButtonKind.Secondary, prefs, english, () => _ = vm.AnswerCanvasRoom(false));
        _room = new Border
        {
            Name = Names.Room, IsVisible = false, Padding = new Thickness(8, 6), Margin = new Thickness(0, 4), CornerRadius = new CornerRadius(6),
            Child = new StackPanel { Spacing = 6, Children = { _roomText, RecordsUi.Wrap(yes, no) } },
        };
        _room[!Border.BackgroundProperty] = Leaf.Res("WarnSoft");
        SetRow(_room, 1);
        Children.Add(_room);

        AutomationProperties.SetName(_surface, T("projects.tab.canvas"));
        _surface.Activated += i => { if (Key(i) is { } k) _ = vm.ActivateCanvas(k); };
        _surface.Moved += (cards, dx, dy) => vm.MoveCanvas(cards.Select(Key).OfType<string>().ToList(), dx, dy);
        _surface.UndoAsked += () => _ = vm.UndoCanvas();
        _surface.RedoAsked += () => _ = vm.UndoCanvas(redo: true);
        _surface.ViewChanged += () =>
        {
            var (z, x, y) = _surface.Camera;
            vm.KeepCanvasView(z, x, y);
            _map!.Update();
            AskPictures();
        };
        _surface.Hovered += Hovered;
        _surface.Context += OpenMenu;
        _surface.FindAsked += OpenFind;
        _surface.EscapeAsked += Escape;
        _surface.ChosenChanged += ShowStatus;
        _surface.SizeChanged += (_, e) => vm.SetCanvasColumns(ProjectCanvas.ColumnsFor(e.NewSize.Width));
        vm.CanvasPictureReady += _surface.Refresh;

        // D5 A: the search box, at the top right over the canvas
        _findBox = new TextBox { Name = Names.FindBox, Width = 220, PlaceholderText = T("projects.canvas.find.hint") };
        AutomationProperties.SetName(_findBox, T("projects.canvas.find"));
        _findBox.TextChanged += (_, _) => { if (!_syncing) _ = vm.FindInCanvas(_findBox.Text ?? ""); };
        _findBox.KeyDown += FindKey;
        _findCount = RecordsUi.Label(Names.FindCount, "", LeafMetrics.Small, token: "Muted");
        _findCount.VerticalAlignment = VerticalAlignment.Center;
        _findCount.MinWidth = 64;
        var prev = RecordsUi.Button(Names.FindPrev, "↑", LeafButtonKind.Secondary, prefs, english, () => _ = vm.NextCanvasHit(back: true), tip: T("projects.canvas.find.prev"));
        var next = RecordsUi.Button(Names.FindNext, "↓", LeafButtonKind.Secondary, prefs, english, () => _ = vm.NextCanvasHit(), tip: T("projects.canvas.find.next"));
        AutomationProperties.SetName(prev, T("projects.canvas.find.prev"));
        AutomationProperties.SetName(next, T("projects.canvas.find.next"));
        _find = new Border
        {
            Name = Names.Find, IsVisible = false, Padding = new Thickness(6), Margin = new Thickness(8), CornerRadius = new CornerRadius(6),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _findBox, _findCount, prev, next } },
        };
        _find[!Border.BackgroundProperty] = Leaf.Res("Card");
        _find[!Border.BorderBrushProperty] = Leaf.Res("Line");
        _find.BorderThickness = new Thickness(1);

        // D7 A: the small map, at the bottom right
        _map = new ProjectCanvasMap(_surface) { Name = Names.Map, Margin = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
        AutomationProperties.SetName(_map, T("projects.canvas.map"));

        var stack = new Panel { Children = { _surface, _map, _find } };
        var frame = new Border { Child = stack, CornerRadius = new CornerRadius(6), ClipToBounds = true };
        SetRow(frame, 2);
        Children.Add(frame);

        _status = RecordsUi.Label(Names.Status, "", LeafMetrics.Small, token: "Muted");
        _hover = RecordsUi.Label(Names.Hover, "", LeafMetrics.Small);
        var foot = new StackPanel { Children = { _hover, _status } };
        SetRow(foot, 3);
        Children.Add(foot);
        BuildFiles(stack, foot, prefs, english);          // VW2b
    }

    public ProjectCanvasSurface Surface => _surface;
    public ProjectCanvasMap Map => _map;
    public TextBox FindBox => _findBox;
    public Border FindPanel => _find;
    public TextBlock FindCount => _findCount;
    public RadioButton TreeButton => _tree;
    public RadioButton GridButton => _grid;
    public ComboBox SortBox => _sort;
    public LeafButton FilterButton => _filter;
    public CheckBox MapToggle => _mapToggle;
    public TextBlock StatusLine => _status;
    /// <summary>Copies text to the clipboard (複製路徑); tests give their own.</summary>
    public Func<string, Task>? CopyText { get; set; }

    private string? Key(int card) => _shown is { } l && card >= 0 && card < l.Cards.Count ? l.Cards[card].Key : null;

    /// <summary>Shows what the view model has now (call on the UI thread, after <see cref="ProjectsViewModel.Changed"/>).</summary>
    public void Sync()
    {
        _syncing = true;
        try { SyncNow(); }
        finally { _syncing = false; }
    }

    private void SyncNow()
    {
        var layout = _vm.Canvas;
        if (_lines.IsChecked == _vm.CanvasLines) _lines.IsChecked = !_vm.CanvasLines;
        if (_surface.Lines != _vm.CanvasLines) _surface.SetLines(_vm.CanvasLines);
        if (!ReferenceEquals(layout, _shown))
        {
            bool same = _shown is not null && layout is not null && _shownOf == _vm.CanvasProject;
            var saved = _vm.CanvasSavedView;
            _surface.Show(layout, keepCamera: same, saved: same || saved is null ? null : (saved.Zoom, saved.X, saved.Y));
            _shown = layout;
            _shownOf = _vm.CanvasProject;
            _hover.Text = "";
        }
        if (_vm.CanvasCameraReset)
        {
            _vm.CanvasCameraReset = false;
            _surface.FocusOn(-1);
            _surface.FitAll();
        }
        _surface.SetFaded(_vm.CanvasFaded());
        _surface.SetLit(_vm.CanvasLit());
        if (layout is not null && _vm.TakeCanvasFlash() is { } flash && layout.IndexOf(flash) is >= 0 and var at) _surface.Flash(at);

        _tree.IsChecked = !_vm.CanvasGrid;
        _grid.IsChecked = _vm.CanvasGrid;
        _sort.IsVisible = _vm.CanvasGrid;
        _sort.SelectedIndex = _vm.CanvasSort switch { "date" => 1, "kind" => 2, _ => 0 };
        _lines.IsEnabled = !_vm.CanvasGrid;
        _mapToggle.IsChecked = _vm.CanvasMapOn;
        _map.Off = !_vm.CanvasMapOn;
        _map.Update();

        _find.IsVisible = _vm.CanvasFindOpen;
        if (!_vm.CanvasFindOpen && (_findBox.Text ?? "").Length > 0) _findBox.Text = "";
        _findCount.Text = !_vm.CanvasFindOpen || _vm.CanvasQuery.Length == 0 ? ""
            : _vm.CanvasFinding ? T("projects.canvas.find.looking")
            : _vm.CanvasHits.Count == 0 ? T("projects.canvas.find.none")
            : string.Format(CultureInfo.CurrentCulture, T("projects.canvas.find.count"), _vm.CanvasHitAt + 1, _vm.CanvasHits.Count);

        _room.IsVisible = _vm.CanvasRoomAsk is not null;
        if (_vm.CanvasRoomAsk is { } ask && layout?.IndexOf(ask) is >= 0 and var r)
            _roomText.Text = string.Format(CultureInfo.CurrentCulture, T("projects.canvas.room.ask"), layout.Cards[r].Name, ProjectCanvas.MaxCards);
        ShowStatus();
        AskPictures();
        SyncFiles();          // VW2b
    }

    private void ShowStatus()
    {
        var layout = _vm.Canvas;
        string s = _vm.CanvasSorting ? T("projects.canvas.sorting")
            : _vm.CanvasBuilding && layout is null ? T("projects.canvas.building")
            : layout is null ? ""
            : layout.FoldedForRoom > 0 ? string.Format(CultureInfo.CurrentCulture, T("projects.canvas.count.cut"), layout.Cards.Count, layout.FoldedForRoom, ProjectCanvas.MaxCards)
            : string.Format(CultureInfo.CurrentCulture, T("projects.canvas.count"), layout.Cards.Count);
        if (_surface.Chosen.Count > 1) s += "　" + string.Format(CultureInfo.CurrentCulture, T("projects.canvas.chosen"), _surface.Chosen.Count);
        if (_surface.Focused && _focusName is { } f) s += "　" + string.Format(CultureInfo.CurrentCulture, T("projects.canvas.focused"), f);
        if (_vm.CanvasFilter.Count > 0)
            s += "　" + string.Format(CultureInfo.CurrentCulture, T("projects.canvas.filter.some"),
                string.Join(CultureInfo.CurrentUICulture.TextInfo.ListSeparator + " ", FilterTypes.Where(_vm.CanvasFilter.Contains).Select(f => T("explorer.filter." + f.ToString().ToLowerInvariant()))));
        _status.Text = s;
    }

    private string? _focusName;

    /// <summary>D2, D3 A: the pictures and first lines of the cards on screen that show them (big cards; small ones only when
    /// large enough on screen).</summary>
    private void AskPictures()
    {
        if (_shown is not { } l || !IsVisible) return;
        bool small = _surface.ShowsPictures;
        var want = _surface.OnScreen().Where(i => small || l.HeightOf(i) > ProjectCanvas.CardH + 1).Select(i => l.Cards[i]);
        _vm.WantCanvasPictures(want);
    }

    private void Hovered(int card)
    {
        if (_shown is { } l && card >= 0 && card < l.Cards.Count)
        {
            var c = l.Cards[card];
            _hover.Text = c.Path is { } p ? c.Name + "　" + p : c.Name;
            if (_vm.CanvasAlsoIn(c.Key) is { Length: > 0 } also) _hover.Text += "　" + also;          // VW2b (D13 A)
        }
        else _hover.Text = "";
    }

    // ------------------------------------------------------------------ D5 A: the search

    private void OpenFind()
    {
        _vm.OpenCanvasFind();
        _find.IsVisible = true;
        _findBox.Focus();
        _findBox.SelectAll();
    }

    private void FindKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Avalonia.Input.Key.Enter)
        {
            _ = _vm.NextCanvasHit(back: e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            e.Handled = true;
        }
        else if (e.Key == Avalonia.Input.Key.Escape)
        {
            _vm.CloseCanvasFind();
            _surface.Focus();
            e.Handled = true;
        }
    }

    /// <summary>Esc on the canvas: the search closes, else the focus ends, else no card is chosen.</summary>
    public void Escape()
    {
        if (_vm.CanvasFindOpen) _vm.CloseCanvasFind();
        else if (_surface.Focused) { _surface.FocusOn(-1); _focusName = null; _surface.FitAll(); ShowStatus(); }
        else _surface.ChooseNone();
    }

    /// <summary>聚焦此資料夾 (spec 3).</summary>
    public void FocusCard(int card)
    {
        if (_shown is not { } l || card < 0 || card >= l.Cards.Count) return;
        _focusName = l.Cards[card].Name;
        _surface.FocusOn(card);
        ShowStatus();
    }

    // ------------------------------------------------------------------ D6 A: the filter

    /// <summary>The filter's menu (tests open it without a pointer).</summary>
    public ContextMenu FilterMenu()
    {
        var menu = new ContextMenu { Name = Names.FilterMenu };
        var all = new MenuItem { Name = Names.FilterItem(ExplorerFilter.All), Header = T("explorer.filter.all"), ToggleType = MenuItemToggleType.CheckBox, IsChecked = _vm.CanvasFilter.Count == 0 };
        all.Click += (_, _) => _vm.SetCanvasFilter([]);
        menu.Items.Add(all);
        menu.Items.Add(new Separator());
        foreach (var f in FilterTypes)
        {
            var item = new MenuItem
            {
                Name = Names.FilterItem(f), Header = T("explorer.filter." + f.ToString().ToLowerInvariant()), ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = _vm.CanvasFilter.Contains(f), StaysOpenOnClick = true,
            };
            AutomationProperties.SetName(item, (string)item.Header!);
            item.Click += (_, _) =>
            {
                var set = _vm.CanvasFilter.ToHashSet();
                if (!set.Remove(f)) set.Add(f);
                _vm.SetCanvasFilter(set);
                item.IsChecked = set.Contains(f);
                all.IsChecked = set.Count == 0;
            };
            menu.Items.Add(item);
        }
        return menu;
    }

    private void OpenFilter()
    {
        var menu = FilterMenu();
        menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
        menu.Open(_filter);
    }

    // ------------------------------------------------------------------ the right-click menu (C9 A)

    /// <summary>The menu of a card (tests open it without a pointer).</summary>
    public ContextMenu MenuFor(int card)
    {
        var menu = new ContextMenu { Name = Names.Menu };
        if (Key(card) is not { } key || _shown is not { } l) return menu;
        var c = l.Cards[card];
        MenuItem Do(string name, string textKey, Func<Task> action)
        {
            var m = new MenuItem { Name = Names.MenuItem(name), Header = T(textKey) };
            AutomationProperties.SetName(m, T(textKey));
            m.Click += (_, _) => _ = action();
            menu.Items.Add(m);
            return m;
        }
        if (c.Missing)
        {
            Do("remove", "projects.canvas.menu.remove", () => c.RefId is not null ? _vm.DeleteOnCanvas([key]) : _vm.RemoveFromCanvas(key));
            if (c.RefId is not null) Do("repoint", "projects.canvas.menu.repoint", () => Repoint(key, c.IsFolder));          // VW2b (D14 A)
            if (c.Path is { } gone) Do("copy_path", "projects.canvas.menu.copy_path", () => Copy(gone));
            return menu;
        }
        if (c.Kind is "topics" or "topic")
        {
            TopicMenu(menu, Do, c);          // VW2b (D13 A)
            return menu;
        }
        if (c.Kind is "file" or "note") Do("open", "projects.canvas.menu.open", () => _vm.ActivateCanvas(key));
        if (c.Stale) Do("know", "projects.canvas.menu.know", () => _vm.KnowCanvasRef(key));          // VW2b (D14 A)
        if (c.Path is { } path)
        {
            Do("reveal", "projects.canvas.menu.reveal", () => _vm.RevealFromCanvas(key));
            Do("copy_path", "projects.canvas.menu.copy_path", () => Copy(path));
        }
        if (c.Kind is "file" or "note")
        {
            // D2 A: 顯示成卡片 (the chosen cards, when this one is among them)
            var keys = _surface.Chosen.Contains(card) ? _surface.Chosen.Select(Key).OfType<string>().ToList() : [key];
            bool on = !_vm.CanvasIsCard(key);
            if (!_vm.CanvasGrid)
            {
                if (menu.Items.Count > 0) menu.Items.Add(new Separator());
                Do(on ? "card" : "uncard", on ? "projects.canvas.menu.card" : "projects.canvas.menu.uncard", () => { _vm.SetCanvasCard(keys, on); return Task.CompletedTask; });
            }
        }
        if (c.CanFold && c.Inside > 0)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            Do(c.Folded ? "unfold" : "fold", c.Folded ? "projects.canvas.menu.unfold" : "projects.canvas.menu.fold", () => _vm.FoldCanvas(key, c.Folded));
        }
        if (c.CanFold && !c.Folded && c.Inside > 0)
            Do("focus", "projects.canvas.menu.focus", () => { FocusCard(_shown?.IndexOf(key) ?? -1); return Task.CompletedTask; });
        if (c.CanFold || c.Kind == "project")
            Do("rearrange", "projects.canvas.menu.rearrange", () => { _vm.RearrangeCanvas(c.Kind == "project" ? null : key); return Task.CompletedTask; });
        FileMenu(menu, Do, card, c);          // VW2b
        return menu;
    }

    private async Task Copy(string text)
    {
        if (CopyText is { } copy) await copy(text);
    }

    private void OpenMenu(int card, Point at)
    {
        var menu = MenuFor(card);
        if (menu.Items.Count == 0) return;
        menu.Placement = PlacementMode.Pointer;
        menu.Open(_surface);
    }

    private string T(string key) => _t(key);
}
