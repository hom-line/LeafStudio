using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Records;

namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>S6.83h (H6 A): the left pane opens as Windows' does: ▸ before a folder lists the folders in it (read in the background, at
/// most <see cref="TreeStep"/> at a time), the folder open is lit and the way to it opened; → ← ↑ ↓ and Enter. H7 A: the folders' menus.</summary>
public sealed partial class ExplorerPage
{
    public const int TreeStep = 200;

    private readonly HashSet<string> _treeOpen = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (IReadOnlyList<string> Folders, bool Readable)> _treeKids = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _treeLoading = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _treeShown = new(StringComparer.OrdinalIgnoreCase);
    private int _treeVersion;
    private bool _treeHidden, _treeSoon;
    private string? _treeFollowed = "\0";

    /// <summary>A row of the left pane with its ▸, and the rows inside it when it is open.</summary>
    /// <summary>Which row is open: its top row's name with the folder, so that 文件 pinned and 文件 under 本機 open apart.</summary>
    private static string TreeKeyOf(string top, string path) => top + "|" + path;

    private IEnumerable<Control> TreeOf(Button row, string path, int depth, string? top = null, string? within = null)
    {
        if (_vm.InProject)          // the 專案 page's left pane keeps its rows as they were
        {
            yield return row;
            yield break;
        }
        string name = row.Name ?? "";
        top ??= name;
        string key = TreeKeyOf(top, path);
        bool open = _treeOpen.Contains(key);
        bool known = _treeKids.TryGetValue(path, out var kids);
        if (!known) LoadKids(path);          // so that a folder with none inside loses its ▸
        bool none = known && kids.Folders.Count == 0;
        string title = row.Tag as string is { } p ? (Path.GetFileName(p.TrimEnd('\\')) is { Length: > 0 } n ? n : p) : name;
        var toggle = new Button
        {
            Name = Names.Expand(name), Content = none ? "" : open ? "▾" : "▸", IsEnabled = !none, Focusable = false, Width = 20, MinWidth = 20, MinHeight = 30,
            Padding = new Thickness(0), Background = Brushes.Transparent, BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center, Tag = path,
        };
        toggle[!Button.ForegroundProperty] = Leaf.Res("Muted");
        // S6.83h check: a folder with none inside keeps the space but shows nothing (a disabled button is drawn grey)
        if (none) { toggle.Opacity = 0; toggle.IsHitTestVisible = false; }
        // read out with the row's own name (a top row's has its section, a folder inside the place it is under): the same folder can be in two sections
        within ??= AutomationProperties.GetName(row) is { Length: > 0 } rowName ? rowName : title;
        string spoken = AutomationProperties.GetName(row) is { Length: > 0 } own ? own : title;
        AutomationProperties.SetName(toggle, string.Format(CultureInfo.CurrentCulture, T(open ? "explorer.nav.collapse" : "explorer.nav.expand"), spoken));
        if (!none) ToolTip.SetTip(toggle, AutomationProperties.GetName(toggle));
        toggle.Click += (_, e) => { e.Handled = true; ToggleTree(key, path); };
        row.KeyDown += (_, e) => TreeKey(e, row, key, path);
        // the ▸ inside the row, before its name: the row stays one button of the pane (a click on ▸ is the ▸'s only)
        var inner = row.Content as Control;
        row.Content = null;
        row.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { toggle, inner ?? new TextBlock() } };
        row.Padding = new Thickness(2 + depth * 14, 2, 8, 2);
        yield return row;
        if (!open) yield break;
        if (!known)
        {
            var wait = RecordsUi.Label("", T("explorer.status.loading"), LeafMetrics.Small, token: "Muted");
            wait.Margin = new Thickness(depth * 14 + 40, 2, 0, 2);
            yield return wait;
            yield break;
        }
        int shown = _treeShown.TryGetValue(path, out int s) ? s : TreeStep;
        for (int i = 0; i < Math.Min(shown, kids.Folders.Count); i++)
        {
            string child = kids.Folders[i];
            string text = Path.GetFileName(child) is { Length: > 0 } c ? c : child;
            var sub = NavRow(name + "_" + i.ToString(CultureInfo.InvariantCulture), text, child, glyph: "open");
            ToolTip.SetTip(sub, child);
            sub.ContextMenu = FolderMenu(child, "tree", i);
            AutomationProperties.SetName(sub, text + ", " + within);
            foreach (var x in TreeOf(sub, child, depth + 1, top, within)) yield return x;
        }
        if (kids.Folders.Count > shown)
        {
            var more = NavButton(Names.More(name), string.Format(CultureInfo.CurrentCulture, T("explorer.nav.more"), kids.Folders.Count - shown), false, false, () =>
            {
                _treeShown[path] = shown + TreeStep;
                TreeChanged();
            });
            more.Padding = new Thickness(depth * 14 + 40, 4, 8, 4);
            AutomationProperties.SetName(more, (more.Content as string ?? AutomationProperties.GetName(more)) + ", " + spoken);
            yield return more;
        }
    }

    private void ToggleTree(string key, string path, bool? open = null)
    {
        bool now = _treeOpen.Contains(key);
        if ((open ?? !now) == now) return;
        if (now) _treeOpen.Remove(key);
        else
        {
            _treeOpen.Add(key);
            LoadKids(path);
        }
        TreeChanged();
        string top = key[..key.IndexOf('|')];
        Post(() => _nav.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name is { } n && (n == top || n.StartsWith(top + "_", StringComparison.Ordinal))
            && !n.EndsWith("_Expand", StringComparison.Ordinal) && b.Tag is string p && string.Equals(p, path, StringComparison.OrdinalIgnoreCase))?.Focus());
    }

    /// <summary>Whether the folder's row is open (tests).</summary>
    internal bool TreeIsOpen(string path) => _treeOpen.Any(k => k.EndsWith("|" + path, StringComparison.OrdinalIgnoreCase));

    /// <summary>The folders read for the left pane are read again (another 隱藏的項目, or a change inside).</summary>
    private void ForgetTree(string? path = null)
    {
        if (path is null) _treeKids.Clear();
        else _treeKids.Remove(path);
        TreeChanged();
    }

    /// <summary>The folder open was listed again: its folders in the left pane are read again too.</summary>
    private void OnListedTree()
    {
        if (_vm.Folder is { } f && _treeKids.ContainsKey(f)) ForgetTree(f);
    }

    private void LoadKids(string path)
    {
        if (_treeKids.ContainsKey(path) || !_treeLoading.Add(path)) return;
        bool hidden = _vm.ShowHidden;
        _ = Task.Run(() => ExplorerLister.TreeFolders(path, hidden)).ContinueWith(t =>
        {
            _treeLoading.Remove(path);
            if (hidden != _vm.ShowHidden) return;
            _treeKids[path] = t.Result;
            if (TreeIsOpen(path)) TreeChanged();
            else if (t.Result.Folders.Count == 0)          // only its ▸ goes: the pane is not drawn again
                foreach (var toggle in _nav.GetVisualDescendants().OfType<Button>().Where(b => b.Name?.EndsWith("_Expand", StringComparison.Ordinal) == true
                             && b.Tag is string p && string.Equals(p, path, StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    toggle.Content = "";
                    toggle.IsEnabled = false;
                    toggle.Opacity = 0;
                    toggle.IsHitTestVisible = false;
                    ToolTip.SetTip(toggle, null);
                }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>The pane is drawn again once, however many listings came back together.</summary>
    private void TreeChanged()
    {
        _treeVersion++;
        if (_treeSoon) return;
        _treeSoon = true;
        Post(() =>
        {
            _treeSoon = false;
            ShowNav();
        });
    }

    /// <summary>The folder open: the way to it is opened under 本機 (its 桌面, 文件… first, then its drive), and it is brought into view.</summary>
    private void FollowTree()
    {
        if (_treeHidden != _vm.ShowHidden)
        {
            _treeHidden = _vm.ShowHidden;
            _treeKids.Clear();
            _treeVersion++;
        }
        string? folder = _vm.Folder;
        if (string.Equals(folder, _treeFollowed, StringComparison.OrdinalIgnoreCase)) return;
        _treeFollowed = folder;
        if (folder is null || !_vm.Sections.IsOpen(Names.NavPc)) return;
        var roots = _vm.Places.Own.Select(o => o.Item2).Where(Directory.Exists).Select((p, i) => (Path: p, Top: Names.NavRow("own", i)))
            .Concat(_vm.Drives.Select((d, i) => (Path: d.Item1, Top: Names.NavRow("drive", i))));
        var (root, rootTop) = roots.FirstOrDefault(r => ExplorerPaths.Within(folder, r.Path));
        if (root is null) return;
        var way = new List<string>();
        for (string? a = ExplorerPaths.Parent(folder); a is not null && ExplorerPaths.Within(a, root); a = ExplorerPaths.Parent(a)) way.Add(a);
        foreach (string a in way)
        {
            _treeOpen.Add(TreeKeyOf(rootTop, a));
            LoadKids(a);
        }
        _treeVersion++;
        Post(() => Post(() => TreeRow(folder)?.BringIntoView()));
    }

    /// <summary>The row of <paramref name="path"/> in the left pane (under 本機 first).</summary>
    private Button? TreeRow(string path) => _nav.GetVisualDescendants().OfType<Button>()
        .Where(b => b.Tag is string p && string.Equals(p, path, StringComparison.OrdinalIgnoreCase) && b.Name is { } n && !n.EndsWith("_Expand", StringComparison.Ordinal))
        .OrderByDescending(b => b.Name!.Contains("_own_", StringComparison.Ordinal) || b.Name!.Contains("_drive_", StringComparison.Ordinal)).FirstOrDefault();

    /// <summary>→ opens (or goes into), ← closes (or goes up), ↑ ↓ go from row to row; Enter opens the folder (the button's own).</summary>
    private void TreeKey(KeyEventArgs e, Button row, string key, string path)
    {
        if (e.KeyModifiers != KeyModifiers.None) return;
        switch (e.Key)
        {
            case Key.Right:
                if (!_treeOpen.Contains(key)) ToggleTree(key, path, true);
                else if (_treeKids.TryGetValue(path, out var kids) && kids.Folders.Count > 0) FocusNavRow(row, 1);
                break;
            case Key.Left:
                if (_treeOpen.Contains(key)) ToggleTree(key, path, false);
                else if (ExplorerPaths.Parent(path) is { } up && TreeRowNear(row, up) is { } parent) parent.Focus();
                break;
            case Key.Down: FocusNavRow(row, 1); break;
            case Key.Up: FocusNavRow(row, -1); break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>The row of <paramref name="path"/> just above <paramref name="row"/> (the same folder can be in two sections).</summary>
    private Button? TreeRowNear(Button row, string path)
    {
        var rows = NavRows();
        int at = rows.IndexOf(row);
        for (int i = at - 1; i >= 0; i--)
            if (rows[i].Tag is string p && string.Equals(p, path, StringComparison.OrdinalIgnoreCase)) return rows[i];
        return null;
    }

    private List<Button> NavRows() => _nav.GetVisualDescendants().OfType<Button>()
        .Where(b => b.IsEffectivelyVisible && b.Focusable && b.Name is { } n && n.StartsWith("Explorer_Nav_", StringComparison.Ordinal) && !n.EndsWith("_Expand", StringComparison.Ordinal)).ToList();

    private void FocusNavRow(Button from, int step)
    {
        var rows = NavRows();
        int at = rows.IndexOf(from);
        if (at >= 0 && at + step >= 0 && at + step < rows.Count) rows[at + step].Focus();
    }

    // ------------------------------------------------------------------ the folders' menus (H7 A)

    /// <summary>開啟, 在新視窗開啟, then 取消釘選, 上移, 下移 (a pinned folder) or 釘選 (and 從清單移除 for a 常用資料夾), and 內容.</summary>
    private ContextMenu FolderMenu(string path, string section, int index)
    {
        var menu = new ContextMenu { Name = Names.Menu };
        menu.Items.Add(MenuLine("nav_open", "explorer.act.open", () => _vm.Go(path)));
        if (_vm.CanNewWindow) menu.Items.Add(MenuLine("nav_window", "explorer.act.new_window", () => { _vm.OpenInNewWindow(path); return Task.CompletedTask; }));
        menu.Items.Add(new Separator());
        if (_vm.Quick.IsPinned(path))
        {
            menu.Items.Add(MenuLine("nav_unpin", "explorer.unpin", () => { _vm.Unpin(path); return Task.CompletedTask; }));
            if (section == "pinned")
            {
                var up = MenuLine("nav_up", "explorer.pin.up", () => { _vm.Quick.MovePinned(path, index - 1); return Task.CompletedTask; });
                up.IsEnabled = index > 0;
                var down = MenuLine("nav_down", "explorer.pin.down", () => { _vm.Quick.MovePinned(path, index + 1); return Task.CompletedTask; });
                down.IsEnabled = index < _vm.Quick.Pinned.Count - 1;
                menu.Items.Add(up);
                menu.Items.Add(down);
            }
        }
        else menu.Items.Add(MenuLine("nav_pin", "explorer.pin", () => { _vm.Pin(path); return Task.CompletedTask; }));
        if (section == "frequent") menu.Items.Add(MenuLine("nav_remove", "explorer.remove_from_list", () => { _vm.Quick.RemoveFrequent(path); return Task.CompletedTask; }));
        if (!_vm.InProject)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuLine("nav_properties", "explorer.act.properties", async () =>
            {
                if (await Task.Run(() => ExplorerLister.ItemAt(path)) is { } item) await _vm.ShowProperties(item);
            }));
        }
        return menu;
    }
}
