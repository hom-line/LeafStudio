using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using DuplexScanPDF.Shell.UI.Design;
using LeafStem.UI.Controls;

namespace LeafStem.UI.Workbench;

/// <summary>S6.61: the file tree. One list of rows, of which only those on the screen are made.</summary>
internal sealed class TreePane : DockPanel
{
    public const string TreeName = "WorkbenchTree", AllName = "WorkbenchShowAll", RefreshName = "WorkbenchRefresh", NewFileName = "WorkbenchNewFile", NewFolderName = "WorkbenchNewFolder", RenameName = "WorkbenchRename";
    private readonly WorkbenchViewModel _vm;
    private readonly ListBox _tree;

    public TreePane(WorkbenchViewModel vm, UiPrefs? prefs, bool english)
    {
        _vm = vm;
        var all = new CheckBox { Name = AllName, Content = vm.T("workbench.all"), IsChecked = vm.ShowAll, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(all, vm.T("workbench.all.tip"));
        all.IsCheckedChanged += (_, _) => _ = vm.SetShowAll(all.IsChecked == true);
        var refresh = new LeafButton(LeafButtonKind.Icon, vm.T("workbench.refresh"), "rescan", prefs, english) { Name = RefreshName };
        refresh.Click += (_, _) => _ = vm.RefreshTree();
        var head = new DockPanel { Margin = new Thickness(8, 4) };
        SetDock(refresh, Dock.Right);
        head.Children.Add(refresh);
        if (vm.HasHistory)          // S6.62
        {
            foreach (var (name, key, glyph, make) in new (string, string, string, Func<TreeRow?, Task>)[] { (NewFolderName, "workbench.new.folder", "open", vm.NewFolder), (NewFileName, "workbench.new.file", "add-file", vm.NewFile) })
            {
                var b = new LeafButton(LeafButtonKind.Icon, vm.T(key), glyph, prefs, english) { Name = name };
                b.Click += (_, _) => _ = make(_tree!.SelectedItem as TreeRow);
                SetDock(b, Dock.Right);
                head.Children.Add(b);
            }
        }
        head.Children.Add(all);
        SetDock(head, Dock.Top);
        Children.Add(head);
        _tree = new ListBox
        {
            Name = TreeName, ItemsSource = vm.Rows, Background = Brushes.Transparent, ItemTemplate = new FuncDataTemplate<TreeRow>((row, _) => row is null ? null : Cell(row), false),
        };
        AutomationProperties.SetName(_tree, vm.T("workbench.files"));
        _tree.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters = { new Setter(TemplatedControl.PaddingProperty, new Thickness(4, 3)), new Setter(MinHeightProperty, 28.0) },
        });
        _tree.DoubleTapped += (_, e) => { if ((e.Source as Control)?.DataContext is TreeRow row) Open(row); };
        _tree.AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        // S6.62: the tree is read again after something is made or renamed: the same row stays chosen
        string? chosen = null;
        _tree.SelectionChanged += (_, _) => { if (_tree.SelectedItem is TreeRow row) chosen = row.Entry.Path; };
        AttachedToVisualTree += (_, _) => vm.Rows.CollectionChanged += OnRows;
        DetachedFromVisualTree += (_, _) => vm.Rows.CollectionChanged -= OnRows;
        void OnRows(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => Dispatcher.UIThread.Post(() =>
        {
            if (_tree.SelectedItem is not null || chosen is null || vm.Rows.FirstOrDefault(r => r.Entry.Path.Equals(chosen, StringComparison.OrdinalIgnoreCase)) is not { } same) return;
            _tree.SelectedItem = same;
            if (TopLevel.GetTopLevel(_tree)?.FocusManager?.GetFocusedElement() is null or Window && _tree.IsEffectivelyEnabled) Move(_tree.SelectedIndex);
        });
        if (vm.HasHistory)
        {
            var menu = new LeafMenuFlyout();
            void Item(string key, Action<TreeRow?> click, KeyGesture? keys = null, bool needsRow = false)
            {
                var item = new MenuItem { Header = vm.T(key), InputGesture = keys };
                item.Click += (_, _) => click(_tree.SelectedItem as TreeRow);
                if (needsRow) menu.Opening += (_, _) => item.IsEnabled = _tree.SelectedItem is TreeRow;
                menu.Items.Add(item);
            }
            Item("workbench.new.file", row => _ = vm.NewFile(row));
            Item("workbench.new.folder", row => _ = vm.NewFolder(row));
            Item("workbench.rename", row => { if (row is not null) _ = vm.Rename(row); }, new KeyGesture(Key.F2), needsRow: true);
            _tree.ContextFlyout = menu;
        }
        Children.Add(_tree);
    }

    internal ListBox Tree => _tree;
    internal TreeRow? Chosen => _tree.SelectedItem as TreeRow;

    private void Open(TreeRow row)
    {
        if (row.Entry.IsFolder) _ = _vm.Toggle(row);
        else _ = _vm.OpenFile(row.Entry.Path);
    }

    private Control Cell(TreeRow row)
    {
        var entry = row.Entry;
        var arrow = new Button
        {
            Width = 22, MinHeight = 22, Padding = new Thickness(0), Background = Brushes.Transparent, BorderThickness = new Thickness(0), Focusable = false,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsVisible = entry is { IsFolder: true, IsLink: false },
        };
        arrow.Click += (_, _) => _ = _vm.Toggle(row);
        AutomationProperties.SetAccessibilityView(arrow, AccessibilityView.Raw);
        var name = new TextBlock { Text = entry.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = entry.IsFolder ? FontWeight.SemiBold : FontWeight.Normal };
        var note = new TextBlock { VerticalAlignment = VerticalAlignment.Center, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
        note[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
        var cell = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(row.Depth * 14 + (arrow.IsVisible ? 0 : 26), 0, 0, 0), Background = Brushes.Transparent };
        cell.Children.Add(arrow);
        if (!entry.IsFolder)
        {
            var badge = new TextBlock { Text = LanguageGrammarRegistry.GetFileBadge(entry.Name).BadgeText, MinWidth = 26, VerticalAlignment = VerticalAlignment.Center, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Label) };
            badge[!TextBlock.ForegroundProperty] = Leaf.Res("Accent");
            AutomationProperties.SetAccessibilityView(badge, AccessibilityView.Raw);
            cell.Children.Add(badge);
        }
        cell.Children.Add(name);
        cell.Children.Add(note);
        ToolTip.SetTip(cell, WorkbenchPage.PathTip(entry.Path));
        void Draw()
        {
            bool open = row.State == FolderState.Open;
            arrow.Content = open ? "▾" : FlowDirection == FlowDirection.RightToLeft ? "◂" : "▸";
            note.Text = entry.IsLink ? _vm.T("workbench.link") : row.State switch { FolderState.Opening => "…", FolderState.Unreadable => _vm.T("workbench.unreadable"), _ => "" };
            // S6.83b: a change an AI program proposed waits here (a folder: inside it)
            bool waits = note.Text.Length == 0 && _vm.ProposalFor(entry.Path, entry.IsFolder);
            if (waits) note.Text = _vm.T("workbench.ai.mark");
            note[!TextBlock.ForegroundProperty] = Leaf.Res(waits ? "Warn" : "Muted");
            string state = !entry.IsFolder || entry.IsLink ? "" : ", " + _vm.T(open ? "workbench.folder.open" : "workbench.folder.closed");
            string said = entry.Name + state + (note.Text.Length > 1 ? ", " + note.Text : "");
            AutomationProperties.SetName(cell, said);
            if (_tree.ContainerFromItem(row) is { } item) AutomationProperties.SetName(item, said);
        }
        cell.AttachedToVisualTree += (_, _) => { row.Redraw = Draw; Draw(); };
        cell.DetachedFromVisualTree += (_, _) => { if (row.Redraw == Draw) row.Redraw = null; };
        return cell;
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (_tree.SelectedItem is not TreeRow row || e.KeyModifiers != KeyModifiers.None) return;
        var (close, open) = FlowDirection == FlowDirection.RightToLeft ? (Key.Right, Key.Left) : (Key.Left, Key.Right);
        if (e.Key == Key.Enter) Open(row);
        else if (e.Key == Key.F2 && _vm.HasHistory) _ = _vm.Rename(row);
        else if (e.Key == open && row.Entry is { IsFolder: true, IsLink: false })
        {
            if (row.State != FolderState.Open) _ = _vm.Toggle(row);
            else if (_tree.SelectedIndex + 1 is var next && next < _vm.Rows.Count && _vm.Rows[next].Depth > row.Depth) Move(next);
        }
        else if (e.Key == close)
        {
            if (row.State == FolderState.Open) _ = _vm.Toggle(row);
            else
            {
                int i = _tree.SelectedIndex;
                while (i >= 0 && _vm.Rows[i].Depth >= row.Depth) i--;
                if (i >= 0) Move(i);
            }
        }
        else return;
        e.Handled = true;
    }

    private void Move(int i)
    {
        if (i >= _vm.Rows.Count) return;
        _tree.SelectedIndex = i;
        _tree.ScrollIntoView(i);
        _tree.ContainerFromIndex(i)?.Focus();
    }
}
