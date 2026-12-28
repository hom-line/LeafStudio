using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DuplexScanPDF.Notes.UI.Controls;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Records;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>Spec _handoff/CANVAS_PREVIEW_SPEC_zh_TW.md (P1-P5 A): the 畫布（預覽） tab. The note graph's
/// <see cref="GraphSurface"/> draws it, unchanged: folders are squares, files circles, notes diamonds (P5 A); names show
/// when zoomed in close enough, and the pointer resting on one shows its name and path. 全部顯示, 隱藏連線, 重新整理, and
/// 回到整個專案 when one folder is drawn alone. Read only.</summary>
public sealed class CanvasPreviewView : Grid
{
    public static class Names
    {
        public const string View = "ProjectsCanvas", Surface = "ProjectsCanvasSurface", Fit = "ProjectsCanvasFit", Lines = "ProjectsCanvasLines",
            Refresh = "ProjectsCanvasRefresh", Whole = "ProjectsCanvasWhole", Status = "ProjectsCanvasStatus", Legend = "ProjectsCanvasLegend",
            Hover = "ProjectsCanvasHover";
    }

    /// <summary>P5 A: project, folder, file, note.</summary>
    private static readonly (string Key, Color Color, int Shape)[] Kinds =
    [
        ("projects.canvas.kind.project", Color.Parse("#8A8F98"), 4),
        ("projects.canvas.kind.folder", Color.Parse("#D9A032"), 1),
        ("projects.canvas.kind.file", Color.Parse("#2F7FD8"), 0),
        ("projects.canvas.kind.note", Color.Parse("#3FA36B"), 3),
    ];

    private readonly ProjectsViewModel _vm;
    private readonly Func<string, string> _t;
    private readonly GraphSurface _surface;
    private readonly CheckBox _lines;
    private readonly LeafButton _whole;
    private readonly TextBlock _status, _hover;
    private CanvasPreviewTree? _shown;
    private bool _linesShown = true;
    private int _set;

    public CanvasPreviewView(ProjectsViewModel vm, Func<string, string> text, UiPrefs? prefs, bool english)
    {
        _vm = vm;
        _t = text;
        Name = Names.View;
        RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto");

        var fit = RecordsUi.Button(Names.Fit, T("projects.canvas.fit"), LeafButtonKind.Secondary, prefs, english, () => _surface!.FitAll());
        _lines = RecordsUi.Check(Names.Lines, T("projects.canvas.hide_lines"));
        _lines.IsCheckedChanged += (_, _) => vm.SetCanvasLines(_lines.IsChecked != true);
        var refresh = RecordsUi.Button(Names.Refresh, T("projects.canvas.refresh"), LeafButtonKind.Secondary, prefs, english, () => _ = vm.LoadCanvas());
        _whole = RecordsUi.Button(Names.Whole, T("projects.canvas.whole"), LeafButtonKind.Secondary, prefs, english, () => _ = vm.CanvasWhole());
        var bar = RecordsUi.Wrap(fit, _lines, refresh, _whole);
        SetRow(bar, 0);
        Children.Add(bar);

        var legend = new StackPanel { Name = Names.Legend, Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 4, 0, 4) };
        foreach (var (key, color, _) in Kinds)
            legend.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 4,
                Children = { new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(color), VerticalAlignment = VerticalAlignment.Center },
                    RecordsUi.Label("", T(key), LeafMetrics.Small, token: "Muted") },
            });
        legend.Children.Add(RecordsUi.Label("", T("projects.canvas.about"), LeafMetrics.Small, token: "Muted"));
        SetRow(legend, 1);
        Children.Add(legend);

        _surface = new GraphSurface { Name = Names.Surface, ClipToBounds = true, MinHeight = 240 };
        AutomationProperties.SetName(_surface, T("projects.tab.canvas"));
        _surface.NodeActivated += id => _ = vm.ActivateCanvas(id);
        _surface.NodeHovered += Hovered;
        var frame = new Border { Child = _surface, CornerRadius = new CornerRadius(6), ClipToBounds = true };
        SetRow(frame, 2);
        Children.Add(frame);

        _status = RecordsUi.Label(Names.Status, "", LeafMetrics.Small, token: "Muted");
        _hover = RecordsUi.Label(Names.Hover, "", LeafMetrics.Small);
        var foot = new StackPanel { Children = { _hover, _status } };
        SetRow(foot, 3);
        Children.Add(foot);
    }

    public GraphSurface Surface => _surface;

    /// <summary>Shows what the view model has now (call on the UI thread, after <see cref="ProjectsViewModel.Changed"/>).</summary>
    public void Sync()
    {
        var tree = _vm.Canvas;
        _whole.IsVisible = _vm.CanvasFocus is not null;
        if (_lines.IsChecked == _vm.CanvasLines) _lines.IsChecked = !_vm.CanvasLines;
        if (!ReferenceEquals(tree, _shown) || _linesShown != _vm.CanvasLines)
        {
            bool newTree = !ReferenceEquals(tree, _shown);
            _shown = tree;
            _linesShown = _vm.CanvasLines;
            if (newTree) _set++;          // a new tree is fitted to the screen; hiding the lines keeps where you are
            _surface.Scene = tree is null ? null : Scene(tree, _vm.CanvasLines, _set);
            _surface.Palette = tree is null ? null : Palette(tree);
            _hover.Text = "";
        }
        _status.Text = _vm.CanvasBuilding ? T("projects.canvas.building")
            : tree is null ? ""
            : string.Format(CultureInfo.CurrentCulture, T(tree.Cut ? "projects.canvas.count.cut" : "projects.canvas.count"), tree.Items.Count, tree.NotDrawn);
    }

    private void Hovered(Guid? id)
    {
        if (id is { } i && _shown?.Items.FirstOrDefault(x => x.Id == i) is { } item)
            _hover.Text = item.Path is { } p ? item.Name + "　" + p : item.Name;
        else _hover.Text = "";
    }

    /// <summary>P3 A: a folder whose contents are not drawn says how many are left.</summary>
    private string Title(CanvasPreviewItem item) =>
        item.More > 0 ? item.Name + string.Format(CultureInfo.CurrentCulture, T("projects.canvas.more"), item.More) : item.Name;

    private GraphScene Scene(CanvasPreviewTree tree, bool lines, int set) => new()
    {
        SetId = set,
        Nodes = tree.Items.Select((item, i) => new GraphSceneNode(item.Id, Title(item), item.IsFolder || item.Kind is "project" or "notes" ? 8 : 0)).ToArray(),
        X = tree.X,
        Y = tree.Y,
        Edges = lines ? tree.Edges : [],
        Final = true,
    };

    private GraphPalette Palette(CanvasPreviewTree tree)
    {
        var items = Kinds.Select((k, i) => new GraphCategoryInfo(k.Key, T(k.Key), 0, k.Color, k.Shape, false, false, false)).ToArray();
        var of = new Dictionary<Guid, int>();
        foreach (var item in tree.Items)
            of[item.Id] = item.Kind switch { "project" => 0, "root" or "folder" => 1, "file" => 2, _ => 3 };
        return new GraphPalette { Of = of, Items = items, OtherMembers = [] };
    }

    private string T(string key) => _t(key);
}
