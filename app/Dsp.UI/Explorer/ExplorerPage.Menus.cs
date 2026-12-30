using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Records;

namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>S6.83f: the right-click menus as Windows has them (F1, F4, F6, F7 A), Windows' 新增 list (F2 A), 復原 (F5 A)
/// and the command bar that took the floating rail's place (Q7 A).</summary>
public sealed partial class ExplorerPage
{
    // ------------------------------------------------------------------ the letters of the menus (F1 A)

    /// <summary>The words with the letter to press: 檢視(_V); in English the letter of the word itself (_View), else
    /// after it.</summary>
    internal string Letter(string text, char letter)
    {
        text = text.Replace("_", "__", StringComparison.Ordinal);
        if (_english)
        {
            int i = text.IndexOf(char.ToString(letter), StringComparison.OrdinalIgnoreCase);
            return i >= 0 ? text.Insert(i, "_") : text + " (_" + letter + ")";
        }
        return text + "(_" + letter + ")";
    }

    // ------------------------------------------------------------------ the right-click menus

    internal ContextMenu MenuFor(bool onItem)
    {
        var menu = new ContextMenu { Name = Names.Menu };
        var groups = new List<List<Control>>();
        var sel = _vm.Selected;
        bool change = _vm.CanChange;
        MenuItem Do(string key, string textKey, Func<Task> action, string? keys = null, char? letter = null) => MenuLine(key, textKey, action, keys, letter);
        MenuItem Sub(string key, string textKey, IEnumerable<Control> items, char? letter = null)
        {
            var m = Do(key, textKey, () => Task.CompletedTask, letter: letter);
            foreach (var i in items) m.Items.Add(i);
            FlipWhenNoRoom(m);
            return m;
        }
        if (onItem && sel.Count > 0)
        {
            // the row of buttons (Windows 11)
            var row = new StackPanel { Name = Names.MenuBar, Orientation = Orientation.Horizontal, Spacing = 2 };
            void Bar(string key, string textKey, string glyph, string keys, Func<Task> action)
            {
                var b = new LeafButton(LeafButtonKind.Icon, T(textKey) + " (" + keys + ")", glyph, _prefs, _english) { Name = Names.MenuItem(key) };
                AutomationProperties.SetName(b, T(textKey));
                b.Click += (_, _) => { menu.Close(); _ = action(); };
                row.Children.Add(b);
            }
            if (!_vm.IsHome && change) Bar("cut", "explorer.act.cut", "cut", "Ctrl+X", () => { _vm.Cut(); return Task.CompletedTask; });
            Bar("copy", "explorer.act.copy", "duplicate", "Ctrl+C", () => { _vm.Copy(); return Task.CompletedTask; });
            if (_vm.CanPaste && change) Bar("paste", "explorer.act.paste", "paste", "Ctrl+V", () => _vm.Paste());
            if (!_vm.IsHome && change && sel.Count == 1) Bar("rename", "explorer.act.rename", "pen", "F2", () => { _vm.StartRename(); return Task.CompletedTask; });
            if (!_vm.IsHome && change) Bar("delete", "explorer.act.delete", "delete", "Delete", () => { _vm.AskDelete(); return Task.CompletedTask; });
            groups.Add([row]);

            var open = new List<Control>();
            if (sel.Count == 1) open.Add(Do("open", sel[0].IsFolder ? "explorer.act.open_here" : "explorer.act.open", () => _vm.Open(sel[0]), "Enter", 'O'));
            if (_vm.OpenWithChoices() is { Count: > 0 } choices)
                open.Add(Sub("open_with", "explorer.act.open_with", choices.Select(w => Do("with_" + w, "explorer.with." + w, () => { _vm.OpenWith(w); return Task.CompletedTask; })), 'H'));
            if (_vm.CanOpenInWindows) open.Add(Do("open_system", "explorer.act.open_system", () => { _vm.OpenInWindows(); return Task.CompletedTask; }, letter: 'S'));
            // S6.83h (H7, H9 A): a folder in a new window, or in the 工作台's terminal
            if (sel.Count == 1 && sel[0].IsFolder && _vm.CanNewWindow) open.Add(Do("new_window", "explorer.act.new_window", () => { _vm.OpenInNewWindow(sel[0].FullPath); return Task.CompletedTask; }, letter: 'E'));
            if (sel.Count == 1 && sel[0].IsFolder && _vm.CanOpenTerminal) open.Add(Do("terminal", "explorer.act.terminal", () => { _vm.OpenTerminal(sel[0].FullPath); return Task.CompletedTask; }, letter: 'T'));
            groups.Add(open);
            if (sel.Count == 1 && sel[0].IsFolder && !_vm.IsHome && change) groups.Add([Sub("new", "explorer.act.new", NewItems(sel[0].FullPath, Do), 'W')]);

            var keep = new List<Control>();
            if (_vm.CanAddSource) keep.Add(Do("source", "explorer.act.source", () => _vm.AskSource(), letter: 'J'));
            if (_vm.CanCancelSource) keep.Add(Do("unsource", "explorer.act.unsource", () => _vm.AskUnsource(), letter: 'J'));
            if (sel.Count == 1 && sel[0].IsFolder && !_vm.Quick.IsPinned(sel[0].FullPath))
                keep.Add(Do("pin", "explorer.pin", () => { _vm.Pin(sel[0].FullPath); return Task.CompletedTask; }, letter: 'P'));
            if (_vm.CanAskAi && sel.Any(s => !s.IsFolder)) keep.Add(Do("ask_ai", "explorer.act.ask_ai", () => _vm.AskAi(), letter: 'I'));          // S6.83h (H10 A)
            if (_vm.CanvasProjectOf() is not null) keep.Add(Do("show_canvas", "explorer.act.show_canvas", () => { _vm.ShowInCanvas(); return Task.CompletedTask; }, letter: 'V'));          // VW1 (C9 A)
            if (NoteItems(Do) is { Count: > 0 } notes) keep.Add(Sub("add_note", "explorer.act.add_note", notes, 'N'));          // S6.83h (H11 A)
            groups.Add(keep);

            var about = new List<Control> { Sub("copy_path", "explorer.act.copy_path", CopyPathItems(Do), 'A') };          // S6.83h (H8 A): four ways
            if (sel.Count == 1) about.Add(Do("properties", "explorer.act.properties", () => _vm.ShowProperties(), letter: 'R'));
            groups.Add(about);
            if (_vm.CanDeleteForever) groups.Add([Do("forever", "explorer.act.forever", () => { _vm.AskForever(); return Task.CompletedTask; }, "Shift+Delete")]);          // R1 A: last, apart
        }
        else if (!_vm.IsHome && _vm.Folder is { } folder)
        {
            // F1 A: as Windows' own menu: 檢視, 排序方式, 重新整理 | 貼上, 復原 | 新增 | the folder's own | 內容
            groups.Add([
                Sub("view", "explorer.act.view", ViewItems(Do), 'V'),
                Sub("sort", "explorer.act.sort_by", SortItems(Do), 'O'),
                Do("refresh", "explorer.act.refresh", () => _vm.Refresh(), "F5", 'E'),
            ]);
            var edit = new List<Control>();
            if (_vm.CanPaste && change) edit.Add(Do("paste", "explorer.act.paste", () => _vm.Paste(), "Ctrl+V", 'P'));
            if (_vm.CanUndo) edit.Add(Do("undo", "=" + _vm.UndoText, () => _vm.Undo(), "Ctrl+Z", 'U'));
            groups.Add(edit);
            if (change) groups.Add([Sub("new", "explorer.act.new", NewItems(folder, Do), 'W')]);
            var here = new List<Control>();
            if (_vm.CanOpenFolderInEditor) here.Add(Do("open_workbench", "explorer.act.open_workbench", () => { _vm.OpenFolderInEditor(); return Task.CompletedTask; }, letter: 'B'));
            if (_vm.CanOpenTerminal) here.Add(Do("terminal", "explorer.act.terminal", () => { _vm.OpenTerminal(folder); return Task.CompletedTask; }, letter: 'T'));          // S6.83h (H9 A)
            if (!_vm.Quick.IsPinned(folder)) here.Add(Do("pin_here", "explorer.pin.here", () => { _vm.Pin(folder); return Task.CompletedTask; }, letter: 'Q'));
            groups.Add(here);
            if (ExplorerLister.ItemAt(folder) is { } me) groups.Add([Do("properties", "explorer.act.properties", () => _vm.ShowProperties(me), letter: 'R')]);
        }
        foreach (var g in groups.Where(g => g.Count > 0 && !(g[0] is StackPanel { Children.Count: 0 })))
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            foreach (var c in g) menu.Items.Add(c);
        }
        return menu;
    }

    /// <summary>One line of a menu; <paramref name="textKey"/> starting with "=" is the words themselves.</summary>
    private MenuItem MenuLine(string key, string textKey, Func<Task> action, string? keys = null, char? letter = null)
    {
        string text = textKey.StartsWith('=') ? textKey[1..] : T(textKey);
        var m = new MenuItem { Name = Names.MenuItem(key), Header = letter is { } l ? Letter(text, l) : text.Replace("_", "__", StringComparison.Ordinal) };
        if (keys is not null) m.InputGesture = KeyGesture.Parse(keys);
        AutomationProperties.SetName(m, text);
        m.Click += (_, _) => _ = action();
        return m;
    }

    private delegate MenuItem MakeItem(string key, string textKey, Func<Task> action, string? keys = null, char? letter = null);

    /// <summary>新增 ▸: 資料夾, the 檔案總管's own kinds, then Windows' list (F2 A) with Windows' pictures.</summary>
    private List<Control> NewItems(string folder, MakeItem make)
    {
        var items = new List<Control> { make("new_folder", "explorer.new.folder", () => _vm.NewFileIn(folder, "folder"), "Ctrl+Shift+N", 'F'), new Separator() };
        items.AddRange(ExplorerViewModel.NewKinds.Select(k => make("new_" + k.Kind, "explorer.new." + k.Kind, () => _vm.NewFileIn(folder, k.Kind))));
        var windows = _vm.ShellNewKinds;
        if (windows.Count > 0) items.Add(new Separator());
        foreach (var kind in windows)
        {
            var m = make("new_win" + kind.Extension.TrimStart('.').ToLowerInvariant(), "=" + kind.Name, () => _vm.NewShellFileIn(folder, kind));
            if (_vm.FileIcon(kind.Extension) is { } picture) m.Icon = new Image { Source = picture, Width = 16, Height = 16 };
            items.Add(m);
        }
        return items;
    }

    /// <summary>檢視 ▸ (F4 A): 大圖示, 中圖示, 小圖示, 詳細資料; the one shown has a dot.</summary>
    private List<Control> ViewItems(MakeItem make) =>
    [
        Mark(make("view_icons", "explorer.view.large", () => { _vm.SetViewMode("icons"); return Task.CompletedTask; }, letter: 'R'), _vm.ViewMode == "icons"),
        Mark(make("view_medium", "explorer.view.medium", () => { _vm.SetViewMode("medium"); return Task.CompletedTask; }, letter: 'M'), _vm.ViewMode == "medium"),
        Mark(make("view_small", "explorer.view.small", () => { _vm.SetViewMode("small"); return Task.CompletedTask; }, letter: 'N'), _vm.ViewMode == "small"),
        Mark(make("view_details", "explorer.view.details", () => { _vm.SetViewMode("details"); return Task.CompletedTask; }, letter: 'D'), _vm.ViewMode == "details"),
    ];

    /// <summary>排序方式 ▸ (F7 A): 名稱, 大小, 項目類型, 修改日期; the same one again turns the order around.</summary>
    private List<Control> SortItems(MakeItem make) => new[] { ("name", "explorer.col.name"), ("size", "explorer.col.size"), ("type", "explorer.col.type"), ("date", "explorer.col.modified") }
        .Select(c => (Control)Mark(make("sort_" + c.Item1, c.Item2, () => { _vm.Sort(c.Item1); return Task.CompletedTask; }), _vm.SortBy == c.Item1)).ToList();

    private static MenuItem Mark(MenuItem m, bool on)
    {
        m.ToggleType = MenuItemToggleType.Radio;
        m.IsChecked = on;
        return m;
    }

    // ------------------------------------------------------------------ a sub menu with no room opens the other way (F6 A)

    /// <summary>Which way a sub menu of <paramref name="sub"/> opens beside an item at <paramref name="item"/> on a
    /// screen whose free part is <paramref name="screen"/>: to the left when there is no room on the right (and more on
    /// the left), upwards when there is no room below (and more above).</summary>
    public static (bool Left, bool Up) SubmenuSide(PixelRect item, PixelSize sub, PixelRect screen)
    {
        bool left = item.Right + sub.Width > screen.Right && item.X - screen.X > screen.Right - item.Right;
        bool up = item.Y + sub.Height > screen.Bottom && item.Bottom - screen.Y > screen.Bottom - item.Y;
        return (left, up);
    }

    /// <summary>The sub menu's size before it is shown: as many rows as it has, as wide as a menu usually is.</summary>
    internal static Size SubmenuSize(MenuItem m) => new(280,
        8 + m.Items.Sum(i => i is Separator ? 9 : 32));

    /// <summary>Set before the sub menu opens (the mouse or the keyboard reaches its item), and again as it opens.</summary>
    private static void FlipWhenNoRoom(MenuItem m)
    {
        m.PointerEntered += (_, _) => PlaceSubmenu(m);
        m.GotFocus += (_, _) => PlaceSubmenu(m);
        m.SubmenuOpened += (_, e) => { if (ReferenceEquals(e.Source, m)) PlaceSubmenu(m); };
    }

    private static void PlaceSubmenu(MenuItem m)
    {
        var popup = m.GetVisualDescendants().OfType<Popup>().FirstOrDefault();
        if (popup is null || TopLevel.GetTopLevel(m) is not { } top || top.Screens?.ScreenFromVisual(m) is not { } screen) return;
        double scale = screen.Scaling;
        var item = new PixelRect(m.PointToScreen(new Point(0, 0)), PixelSize.FromSize(m.Bounds.Size, scale));
        var (left, up) = SubmenuSide(item, PixelSize.FromSize(SubmenuSize(m), scale), screen.WorkingArea);
        popup.Placement = (left, up) switch
        {
            (true, true) => PlacementMode.LeftEdgeAlignedBottom,
            (true, false) => PlacementMode.LeftEdgeAlignedTop,
            (false, true) => PlacementMode.RightEdgeAlignedBottom,
            _ => PlacementMode.RightEdgeAlignedTop,
        };
        popup.PlacementConstraintAdjustment = PopupPositionerConstraintAdjustment.FlipX | PopupPositionerConstraintAdjustment.FlipY
            | PopupPositionerConstraintAdjustment.SlideX | PopupPositionerConstraintAdjustment.SlideY;
    }

    // ------------------------------------------------------------------ the command bar (Q7 A)

    /// <summary>What the command bar always has, greyed out when it does not work now (Q7 A); 永久刪除 is in ⋯.</summary>
    internal static readonly IReadOnlySet<string> CommandKeys = new HashSet<string> { "new", "cut", "copy", "paste", "rename", "delete", "sort", "view", "options", "more", "forever", "new_folder" };

    private string? _commandState;

    /// <summary>The 檔案總管's own page: 新增 ▾, 剪下, 複製, 貼上, 改名, 刪除, 排序 ▾, 檢視 ▾, ⋯; then what the selection
    /// also has (開啟, 加成專案來源…); on the right why changes do not work here.</summary>
    private void ShowCommands()
    {
        var sel = _vm.Selected;
        string state = string.Join("|", sel.Select(s => s.FullPath)) + "#" + _vm.Folder + "#" + _vm.Access + _vm.Scope?.Archived + "#" + _vm.CanPaste + "#" + _vm.CanAddSource
            + "#" + _vm.CanCancelSource + "#" + _vm.IsHome + "#" + _vm.Grants.Folders.Count + "#" + string.Join("|", _vm.Quick.Pinned) + "#" + _vm.ViewMode + _vm.SortBy + _vm.SortDescending
            + "#" + _vm.UndoText + _vm.CanUndo + "#" + _vm.ShellNewKinds.Count
            + "#" + string.Join(",", ExplorerOptionsStore.Keys.Select(k => _vm.Options[k]));          // S6.83h (H1 A)
        if (state == _commandState) return;
        _commandState = state;
        _commandItems.Children.Clear();
        _commandNotes.Children.Clear();
        bool change = _vm.CanChange, here = !_vm.IsHome && _vm.Folder is not null;
        LeafButton Icon(string key, string textKey, string glyph, string keys, bool on, Func<Task> action)
        {
            var b = new LeafButton(LeafButtonKind.Icon, T(textKey) + " (" + keys + ")", glyph, _prefs, _english) { Name = Names.Action(key), IsEnabled = on };
            AutomationProperties.SetName(b, T(textKey));
            b.Click += (_, _) => _ = action();
            return b;
        }
        LeafButton Drop(string key, string textKey, string? glyph, bool on, IEnumerable<Control> items)
        {
            var b = RecordsUi.Button(Names.Action(key), T(textKey) + " ▾", LeafButtonKind.Secondary, _prefs, _english, () => { }, glyph: glyph);
            b.IsEnabled = on;
            var flyout = new MenuFlyout();
            foreach (var i in items) flyout.Items.Add(i);
            b.Flyout = flyout;
            return b;
        }
        Control Gap() => new Border { Width = 1, Height = 22, Margin = new Thickness(4, 0), VerticalAlignment = VerticalAlignment.Center, [!Border.BackgroundProperty] = Leaf.Res("Border") };

        _commandItems.Children.Add(Drop("new", "explorer.act.new", "add", here && change, here ? NewItems(_vm.Folder!, MenuLine) : []));
        _commandItems.Children.Add(Gap());
        _commandItems.Children.Add(Icon("cut", "explorer.act.cut", "cut", "Ctrl+X", sel.Count > 0 && here && change, () => { _vm.Cut(); return Task.CompletedTask; }));
        _commandItems.Children.Add(Icon("copy", "explorer.act.copy", "duplicate", "Ctrl+C", sel.Count > 0, () => { _vm.Copy(); return Task.CompletedTask; }));
        _commandItems.Children.Add(Icon("paste", "explorer.act.paste", "paste", "Ctrl+V", _vm.CanPaste && here && change, () => _vm.Paste()));
        _commandItems.Children.Add(Icon("rename", "explorer.act.rename", "pen", "F2", sel.Count == 1 && here && change, () => { _vm.StartRename(); return Task.CompletedTask; }));
        _commandItems.Children.Add(Icon("delete", "explorer.act.delete", "delete", "Delete", sel.Count > 0 && here && change, () => { _vm.AskDelete(); return Task.CompletedTask; }));
        _commandItems.Children.Add(Gap());
        _commandItems.Children.Add(Drop("sort", "explorer.act.sort", null, here, here ? SortItems(MenuLine) : []));
        _commandItems.Children.Add(Drop("view", "explorer.act.view", null, here, here ? ViewItems(MenuLine) : []));
        _commandItems.Children.Add(Drop("options", "explorer.opt", null, true, OptionItems()));          // S6.83h (H1 A)
        var more = new LeafButton(LeafButtonKind.Icon, T("explorer.cmd.more"), "more", _prefs, _english) { Name = Names.Action("more") };
        AutomationProperties.SetName(more, T("explorer.cmd.more"));
        var moreMenu = new MenuFlyout();
        var undo = MenuLine("undo", "=" + _vm.UndoText, () => _vm.Undo(), "Ctrl+Z");
        undo.IsEnabled = _vm.CanUndo;
        var all = MenuLine("select_all", "explorer.act.select_all", () => { _vm.SelectAll(); return Task.CompletedTask; }, "Ctrl+A");
        all.IsEnabled = here;
        var forever = MenuLine("forever", "explorer.act.forever", () => { _vm.AskForever(); return Task.CompletedTask; }, "Shift+Delete");
        forever.IsEnabled = _vm.CanDeleteForever;
        moreMenu.Items.Add(undo);
        var redo = MenuLine("redo", "explorer.act.redo", () => _vm.Redo(), "Ctrl+Y");          // S6.83g (G4 A)
        redo.IsEnabled = _vm.CanRedo;
        moreMenu.Items.Add(redo);
        moreMenu.Items.Add(all);
        moreMenu.Items.Add(new Separator());
        moreMenu.Items.Add(forever);
        more.Flyout = moreMenu;
        _commandItems.Children.Add(more);

        // what the selection or the folder also has (as Windows 11 adds 解壓縮全部 and so on)
        var extra = RailControls().Where(c => c.Name is not { } n || !n.StartsWith(Names.Action(""), StringComparison.Ordinal) || !CommandKeys.Contains(n[Names.Action("").Length..])).ToList();
        var notes = extra.Where(c => c is TextBlock || c.Name is { } n && (n == Names.Action("grant") || n == Names.Action("revoke"))).ToList();
        var rest = extra.Except(notes).ToList();
        if (rest.Count > 0) _commandItems.Children.Add(Gap());
        foreach (var c in rest) _commandItems.Children.Add(c);
        foreach (var c in notes)
        {
            if (c is TextBlock t)
            {
                t.MaxWidth = 300;
                t.TextWrapping = TextWrapping.NoWrap;
                t.TextTrimming = TextTrimming.CharacterEllipsis;
                ToolTip.SetTip(t, t.Text);
            }
            _commandNotes.Children.Add(c);
        }
        _commands.IsVisible = !_vm.IsHome || rest.Count > 0;
    }

    // ------------------------------------------------------------------ renaming on the item's own row (S6.83f)

    private (Panel Host, Control Hidden, Panel Box, double Height)? _inline;

    /// <summary>Puts the name box on the item's row in 詳細資料, or on its card in the 圖示 views. False when the item is
    /// not shown now (then the box goes below the list).</summary>
    private bool StartInlineRename(ExplorerItem item, Control ok, Control cancel)
    {
        Panel? host = null;
        Control? hidden = null;
        if (_list.IsEffectivelyVisible && _list.ContainerFromItem(item) is { } row
            && row.GetVisualDescendants().OfType<Grid>().FirstOrDefault(g => ReferenceEquals(g.Tag, item)) is { } grid)
        {
            hidden = grid.Children.FirstOrDefault(c => Grid.GetColumn(c) == 0);
            host = grid;
        }
        else if (_icons.IsEffectivelyVisible && _icons.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => ReferenceEquals(b.Tag, item)) is { Child: StackPanel card } border)
        {
            hidden = card.Children.Count > 1 ? card.Children[1] : null;
            host = card;
            border.Height = double.NaN;
        }
        if (host is null || hidden is null) return false;
        (_renameBox.Parent as Panel)?.Children.Remove(_renameBox);
        _renameBox.MinWidth = host is Grid ? 160 : 0;
        var box = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { _renameBox, ok, cancel } };
        if (host is not Grid) box.Orientation = Orientation.Vertical;
        hidden.IsVisible = false;
        if (host is Grid) Grid.SetColumnSpan(box, 2);
        host.Children.Add(box);
        _inline = (host, hidden, box, host.Parent is Border b ? b.Height : double.NaN);
        return true;
    }

    private void EndInlineRename()
    {
        if (_inline is not { } i) return;
        _inline = null;
        i.Box.Children.Clear();
        i.Host.Children.Remove(i.Box);
        i.Hidden.IsVisible = true;
        if (i.Host.Parent is Border card && card.Tag is ExplorerItem) card.Height = CardSizeOf(_vm.ViewMode).Height;
    }

    // ------------------------------------------------------------------ dragging (Q5 A)

    private Border _dragLabel = null!;
    private Control? _dragOver;
    private IBrush? _dragOverWas;

    /// <summary>Whether the items can be dropped on <paramref name="folder"/>: a folder that allows changes, not one of
    /// them or inside one of them, and (when moved) not the folder they are in already.</summary>
    internal bool CanDropOn(IReadOnlyList<ExplorerItem> items, string? folder, bool copy)
    {
        if (folder is null || items.Count == 0 || !_vm.Policy.CanWrite(folder)) return false;
        foreach (var i in items)
        {
            if (string.Equals(i.FullPath, folder, StringComparison.OrdinalIgnoreCase)) return false;
            if (i.IsFolder && ExplorerPaths.Within(folder, i.FullPath)) return false;
        }
        return copy || !items.All(i => string.Equals(Path.GetDirectoryName(i.FullPath), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
            || string.Equals(Path.GetDirectoryName(i.FullPath), folder, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The words beside the pointer: 搬移 3 個項目到「報告」, 複製 with Ctrl (or to another drive), or 不能放在這裡
    /// (null: over no folder).</summary>
    internal string? DragHint(IReadOnlyList<ExplorerItem> items, string? folder, bool ctrl)
    {
        if (folder is null) return null;
        bool otherDrive = items.Any(i => !string.Equals(Path.GetPathRoot(i.FullPath), Path.GetPathRoot(folder), StringComparison.OrdinalIgnoreCase));
        bool copy = ctrl || otherDrive;
        if (!CanDropOn(items, folder, copy)) return T("explorer.drag.no");
        string what = items.Count == 1 ? items[0].Name : string.Format(CultureInfo.CurrentCulture, T("explorer.n_items"), items.Count);
        string where = Path.GetFileName(folder.TrimEnd('\\')) is { Length: > 0 } n ? n : folder;
        return string.Format(CultureInfo.CurrentCulture, T(copy ? "explorer.drag.copy" : "explorer.drag.move"), what, where);
    }

    private void DragOver(Point inWindow, Point inPage, IReadOnlyList<ExplorerItem> items, KeyModifiers mods)
    {
        Control? target = null;
        string? folder = null;
        var all = TopLevel.GetTopLevel(this) ?? (InputElement)this;
        for (var v = all.InputHitTest(inWindow) as Visual; v is not null && target is null; v = v.GetVisualParent())
            if (v is Control c && DropFolder(c) is { } f) { target = c; folder = f; }
        bool ctrl = (mods & KeyModifiers.Control) != 0;
        string? hint = DragHint(items, folder, ctrl);
        bool can = folder is not null && CanDropOn(items, folder, ctrl || items.Any(i => !string.Equals(Path.GetPathRoot(i.FullPath), Path.GetPathRoot(folder), StringComparison.OrdinalIgnoreCase)));
        Light(can ? target : null);
        Cursor = new Cursor(folder is null ? StandardCursorType.DragMove : !can ? StandardCursorType.No : ctrl ? StandardCursorType.DragCopy : StandardCursorType.DragMove);
        ShowDragHint(hint, inPage);
        Spring(can ? target : null, folder, can);          // V1.0.0 X3 A
    }

    /// <summary>The folder under the pointer lights up.</summary>
    private void Light(Control? target)
    {
        if (ReferenceEquals(target, _dragOver)) return;
        if (_dragOver is Panel or Border or TemplatedControl) Restore(_dragOver, _dragOverWas);
        _dragOver = target;
        if (target is null) return;
        _dragOverWas = target switch { Panel p => p.Background, Border b => b.Background, TemplatedControl t => t.Background, _ => null };
        var soft = this.FindResource("AccentSoft") as IBrush ?? Brushes.LightBlue;
        switch (target)
        {
            case Panel p: p.Background = soft; break;
            case Border b: b.Background = soft; break;
            case TemplatedControl t: t.Background = soft; break;
        }
    }

    private void Restore(Control c, IBrush? was)
    {
        switch (c)
        {
            case Panel p: p.Background = was; break;
            case Border b when b.Tag is ExplorerItem: PaintCard(b); break;
            case Border b: b.Background = was; break;
            case TemplatedControl t: t.Background = was; break;
        }
    }

    private void ShowDragHint(string? text, Point at)
    {
        _dragLabel.IsVisible = text is not null;
        if (text is null) return;
        ((TextBlock)_dragLabel.Child!).Text = text;
        Canvas.SetLeft(_dragLabel, at.X + 16);
        Canvas.SetTop(_dragLabel, at.Y + 18);
    }

    private void EndDragLook()
    {
        StopSpring();          // V1.0.0 X3 A: a drop, Esc or the end of the drag: nothing more opens
        _dragPointer = null;
        _dragList = null;
        Light(null);
        _dragLabel.IsVisible = false;
        PaintCards();
    }

    /// <summary>Esc while dragging: nothing is moved.</summary>
    internal void CancelDrag()
    {
        _press = null;
        _dragging = false;
        Cursor = Cursor.Default;
        EndDragLook();
    }

    /// <summary>Tests: a drag of <paramref name="items"/> held over <paramref name="target"/> (a folder row, card,
    /// breadcrumb or left-pane folder); returns the words shown.</summary>
    internal string? DragOverForTest(IReadOnlyList<ExplorerItem> items, Control target, bool ctrl)
    {
        _press = (default, items);
        _dragging = true;
        string? folder = DropFolder(target);
        Light(folder is not null && CanDropOn(items, folder, ctrl) ? target : null);
        ShowDragHint(DragHint(items, folder, ctrl), default);
        return _dragLabel.IsVisible ? ((TextBlock)_dragLabel.Child!).Text : null;
    }

    internal bool Dragging => _dragging;
    internal Control? DragLit => _dragOver;
    internal string? DropFolderOf(Control c) => DropFolder(c);
}
