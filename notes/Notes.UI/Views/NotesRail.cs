using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Notes.UI.Views;

/// <summary>The two compact actions below the virtualised notes list.</summary>
internal static class NotesRail
{
    public static ActionRail Create(MainView owner, AllNotesViewModel vm, UiPrefs? prefs)
    {
        string Lang() => vm.Language;
        string T(string key) => NotesText.Get(Lang(), key);
        var icon = new ViewStateIcon { Name = NotesNames.ViewIcon, AnimationsEnabled = () => owner.Prefs?.AnimationsEnabled ?? true };
        var cards = Choice(NotesNames.LayoutCards, "rail.layout.cards", "NotesLayout", Lang());
        var list = Choice(NotesNames.LayoutList, "rail.layout.list", "NotesLayout", Lang());
        var modified = Choice(NotesNames.SortModified, "rail.sort.modified", "NotesSort", Lang());
        var title = Choice(NotesNames.SortTitle, "rail.sort.title", "NotesSort", Lang());
        cards.IsCheckedChanged += (_, _) => { if (cards.IsChecked == true && vm.IsListMode) vm.ToggleListModeCommand.Execute(null); };
        list.IsCheckedChanged += (_, _) => { if (list.IsChecked == true && !vm.IsListMode) vm.ToggleListModeCommand.Execute(null); };
        modified.IsCheckedChanged += (_, _) => { if (modified.IsChecked == true && vm.Sort != NotesSort.Modified) vm.SetSortCommand.Execute("Modified"); };
        title.IsCheckedChanged += (_, _) => { if (title.IsChecked == true && vm.Sort != NotesSort.Title) vm.SetSortCommand.Execute("Title"); };
        var rescan = NotesScreenLeaf.Keyed(new LeafButton(LeafButtonKind.Icon, T("rail.rescan"), "rescan", prefs, DuplexScanPDF.Dsp.ShellText.EnglishBase(Lang()))
        { Name = NotesNames.Rescan, Command = vm.RefreshCommand, Margin = new Thickness(2, 0, 0, 0) }, "rail.rescan", Lang());
        var layout = LeafSegments.Group(cards, list);
        var sort = LeafSegments.Group(modified, title);
        var viewOptions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        viewOptions.Children.Add(layout);
        viewOptions.Children.Add(sort);
        viewOptions.Children.Add(rescan);

        // the folders side by side (the rail is one row high at the bottom of the window); more than two scroll sideways
        var roots = new ItemsControl { Name = NotesNames.RootList };
        var rootScroll = new ScrollViewer { Content = roots, Width = 360,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var add = NotesScreenLeaf.Keyed(new LeafButton(LeafButtonKind.Secondary, T("rail.add_folder"), "open", prefs, DuplexScanPDF.Dsp.ShellText.EnglishBase(Lang()))
        { Name = NotesNames.AddRoot, HorizontalAlignment = HorizontalAlignment.Left }, "rail.add_folder", Lang());
        add.Click += async (_, _) => await owner.AddRootAsync();
        var message = new TextBlock { Name = NotesNames.RootMessage, IsVisible = false, TextWrapping = TextWrapping.Wrap };
        message[!TextBlock.ForegroundProperty] = Leaf.Res("Warn");
        var folders = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center };
        folders.Children.Add(rootScroll);
        folders.Children.Add(add);
        folders.Children.Add(message);

        var rail = new ActionRail(
        [
            new RailSegment("view", T("rail.view.name"), icon,
                () => NotesText.Format(Lang(), "rail.view.status", T(vm.IsListMode ? "rail.layout.list" : "rail.layout.cards"), vm.SortText), viewOptions),
            new RailSegment("folders", T("rail.folders.name"), new LeafIcon { Glyph = "open", Width = 24, Height = 24 },
                () => NotesText.Count(Lang(), "rail.folders.status", vm.Roots.Count), folders),
        ], prefs, T("rail.name")) { Name = NotesNames.Rail, CompactWhenOpen = true };

        void Sync(bool animate)
        {
            cards.IsChecked = !vm.IsListMode;
            list.IsChecked = vm.IsListMode;
            modified.IsChecked = vm.Sort == NotesSort.Modified;
            title.IsChecked = vm.Sort == NotesSort.Title;
            icon.SetState(vm.IsListMode ? NotesLayout.List : NotesLayout.Cards,
                vm.Sort == NotesSort.Title ? NotesOrder.Title : NotesOrder.Modified, animate);
            rail.Refresh();
        }
        Sync(animate: false);
        owner.RailChoicesChanged = () => Sync(animate: true);
        owner.RootMessage = message;
        owner.RebuildRootRows = () =>
        {
            roots.Items.Clear();
            var rootRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            for (int i = 0; i < vm.Roots.Count; i++)
            {
                string path = vm.Roots[i];
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Width = 176,
                    Margin = new Thickness(0, 1) };
                var pathLabel = new TextBlock { Text = path, TextTrimming = TextTrimming.PathSegmentEllipsis,
                    VerticalAlignment = VerticalAlignment.Center, [!TextBlock.FontSizeProperty] = LeafType.Of(12) };
                pathLabel[!TextBlock.ForegroundProperty] = Leaf.Res("Text");
                ToolTip.SetTip(pathLabel, path);
                row.Children.Add(pathLabel);
                var remove = NotesScreenLeaf.Keyed(new LeafButton(LeafButtonKind.Icon, T("rail.remove_folder"), "close", prefs, DuplexScanPDF.Dsp.ShellText.EnglishBase(Lang()))
                { Name = NotesNames.RemoveRootPrefix + i, Command = vm.RemoveRootCommand, CommandParameter = path }, "rail.remove_folder", Lang());
                Grid.SetColumn(remove, 1);
                row.Children.Add(remove);
                rootRow.Children.Add(row);
            }
            roots.Items.Add(rootRow);
            NotesScreenLeaf.Relabel(rail, Lang());
            rail.Refresh();
        };
        owner.LanguageChanged += lang =>
        {
            rail.Segments[0].Name = NotesText.Get(lang, "rail.view.name");
            rail.Segments[1].Name = NotesText.Get(lang, "rail.folders.name");
            AutomationProperties.SetName(rail, NotesText.Get(lang, "rail.name"));
            rail.Relabel();
        };
        owner.RebuildRootRows();
        return rail;
    }

    private static RadioButton Choice(string name, string key, string group, string lang) => NotesScreenLeaf.Keyed(new RadioButton
    { Name = name, GroupName = group, VerticalAlignment = VerticalAlignment.Center }, key, lang);
}
