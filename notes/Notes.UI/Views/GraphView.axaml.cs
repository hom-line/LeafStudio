using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.VisualTree;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Notes.UI.Views;

public partial class GraphView : UserControl
{
    private GraphViewModel? _subscribed;
    private ActionRail? _rail;
    private GraphScopeIcon? _icon;
    private RadioButton? _all, _near1, _near2;
    private ComboBox? _folders;
    private CheckBox? _recording;
    private bool _syncing;
    private bool _attached;

    public GraphView()
    {
        InitializeComponent();
        // S6.83j I7 A: one click opens the note (the side panel follows the pointer instead, J7)
        Surface.NodeActivated += id => (DataContext as GraphViewModel)?.Activate(id);
        SetUpS683j();
        SizeChanged += (_, e) => PlacePanel(e.NewSize.Width);
        DataContextChanged += (_, _) => AttachVm();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        AttachVm();
    }

    private void AttachVm()
    {
        if (!_attached) return;
        if (DataContext is not GraphViewModel vm)
        {
            Unsubscribe();
            return;
        }
        if (_rail is null) BuildRail(vm);
        NotesScreenLeaf.Relabel(this, vm.Language);   // icons built here name themselves in the current language
        RelabelRail(vm);   // S6.58 (agy #6): the language may have changed while the graph was not shown
        if (!ReferenceEquals(_subscribed, vm))
        {
            if (_subscribed is not null) _subscribed.PropertyChanged -= VmChanged;
            vm.PropertyChanged += VmChanged;
            _subscribed = vm;
        }
        Sync(vm, animate: false);
        RebuildLegend(vm);
        FlashReturn(vm);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        Unsubscribe();
        base.OnDetachedFromVisualTree(e);
    }

    private void Unsubscribe()
    {
        if (_subscribed is not null) _subscribed.PropertyChanged -= VmChanged;
        _subscribed = null;
    }

    private void BuildRail(GraphViewModel vm)
    {
        var prefs = NotesScreenLeaf.Prefs(this);
        string lang = vm.Language;
        _icon = new GraphScopeIcon { Name = NotesNames.GraphIcon, AnimationsEnabled = () => NotesScreenLeaf.Prefs(this)?.AnimationsEnabled ?? true };
        _all = Choice(NotesNames.ScopeAll, "graph.scope.all", lang);
        _near1 = Choice(NotesNames.ScopeNear1, "graph.scope.near1", lang, "graph.scope.select_first");
        _near2 = Choice(NotesNames.ScopeNear2, "graph.scope.near2", lang, "graph.scope.select_first");
        _all.IsCheckedChanged += (_, _) => { if (!_syncing && _all.IsChecked == true && DataContext is GraphViewModel current) current.ShowAllCommand.Execute(null); };
        _near1.IsCheckedChanged += (_, _) => { if (!_syncing && _near1.IsChecked == true && DataContext is GraphViewModel current) current.ShowLocalCommand.Execute("1"); };
        _near2.IsCheckedChanged += (_, _) => { if (!_syncing && _near2.IsChecked == true && DataContext is GraphViewModel current) current.ShowLocalCommand.Execute("2"); };
        var scope = LeafSegments.Group(_all, _near1, _near2);
        var folders = new ComboBox { MinWidth = 130, MaxWidth = 170 };
        _folders = folders;
        AutomationProperties.SetName(folders, NotesText.Get(lang, "graph.folder.label"));
        folders.Bind(ItemsControl.ItemsSourceProperty, new Binding("Folders"));
        folders.Bind(SelectingItemsControl.SelectedItemProperty, new Binding("Folder") { Mode = BindingMode.TwoWay });
        var recording = new CheckBox { Name = NotesNames.RecordingOnly };
        _recording = recording;
        AutomationProperties.SetName(recording, NotesText.Get(lang, "graph.filter.recording"));
        recording.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children =
        {
            new LeafIcon { Glyph = "mic", Width = 16, Height = 16, IsHitTestVisible = false },
            NotesScreenLeaf.Keyed(new TextBlock(), "graph.filter.recording", lang)
        } };
        recording.Bind(ToggleButton.IsCheckedProperty, new Binding("RecordingOnly") { Mode = BindingMode.TwoWay });
        var orphans = NotesScreenLeaf.Keyed(new CheckBox { Name = NotesNames.OrphansOnly }, "graph.filter.orphans", lang, "graph.filter.orphans.tip");
        orphans.Bind(ToggleButton.IsCheckedProperty, new Binding("OrphansOnly") { Mode = BindingMode.TwoWay });
        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center,
            Children = { scope, folders, recording, orphans } };
        _rail = new ActionRail([new RailSegment("scope", NotesText.Get(lang, "graph.scope.name"), _icon, () =>
            DataContext is GraphViewModel current ? NotesText.Get(current.Language, current.IsAllMode ? "graph.scope.all" : current.IsDepth2 ? "graph.scope.status.near2" : "graph.scope.status.near1") : NotesText.Get(lang, "graph.scope.all"), options)], prefs, NotesText.Get(lang, "graph.rail.name"))
        { Name = NotesNames.GraphRail, CompactWhenOpen = true };
        GraphRailHost.Children.Add(_rail);
    }

    private static RadioButton Choice(string name, string key, string lang, string? tipKey = null) => NotesScreenLeaf.Keyed(new RadioButton
    { Name = name, GroupName = "GraphScope", VerticalAlignment = VerticalAlignment.Center }, key, lang, tipKey);

    private void VmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is GraphViewModel changed && e.PropertyName == string.Empty) { RelabelRail(changed); return; }
        if (sender is GraphViewModel vm && e.PropertyName is nameof(GraphViewModel.IsAllMode)
            or nameof(GraphViewModel.IsDepth1) or nameof(GraphViewModel.IsDepth2)
            or nameof(GraphViewModel.RecordingOnly) or nameof(GraphViewModel.OrphansOnly)
            or nameof(GraphViewModel.SelectedId)) Sync(vm, animate: true);
        if (sender is GraphViewModel v2) S683jChanged(v2, e.PropertyName);
    }

    private void RelabelRail(GraphViewModel vm)
    {
        if (_rail is null) return;
        _rail.Segments[0].Name = NotesText.Get(vm.Language, "graph.scope.name");
        AutomationProperties.SetName(_rail, NotesText.Get(vm.Language, "graph.rail.name"));
        if (_folders is not null) AutomationProperties.SetName(_folders, NotesText.Get(vm.Language, "graph.folder.label"));
        if (_recording is not null) AutomationProperties.SetName(_recording, NotesText.Get(vm.Language, "graph.filter.recording"));
        _rail.Relabel();
        NotesScreenLeaf.Relabel(_rail, vm.Language);
    }

    private void Sync(GraphViewModel vm, bool animate)
    {
        if (_all is null || _near1 is null || _near2 is null || _icon is null) return;
        _syncing = true;
        _all.IsChecked = vm.IsAllMode;
        _near1.IsChecked = vm.IsDepth1;
        _near2.IsChecked = vm.IsDepth2;
        _near1.IsEnabled = vm.ShowLocalCommand.CanExecute(null);
        _near2.IsEnabled = vm.ShowLocalCommand.CanExecute(null);
        _syncing = false;
        _icon.SetState(vm.IsAllMode ? GraphScope.All : vm.IsDepth2 ? GraphScope.Near2 : GraphScope.Near1,
            vm.RecordingOnly, vm.OrphansOnly, animate);
        _rail?.Refresh();
    }

    /// <summary>Phone width: the selected-note panel sits at the bottom, full width, so the picture stays visible.</summary>
    private void PlacePanel(double width)
    {
        bool narrow = width < 600;
        SelectedPanel.HorizontalAlignment = narrow ? Avalonia.Layout.HorizontalAlignment.Stretch : Avalonia.Layout.HorizontalAlignment.Right;
        SelectedPanel.VerticalAlignment = narrow ? Avalonia.Layout.VerticalAlignment.Bottom : Avalonia.Layout.VerticalAlignment.Top;
        SelectedPanel.Width = narrow ? double.NaN : 280;
        SelectedPanel.MaxHeight = narrow ? 260 : 420;
        SelectedPanel.Margin = narrow ? new Avalonia.Thickness(10, 10, 10, 30) : new Avalonia.Thickness(16);
    }
}
