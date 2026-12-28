using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using DuplexScanPDF.Shell.UI.Design;
using LeafStem.Engine.History;

namespace LeafStem.UI.Workbench;

/// <summary>S6.62: 看差異, and 本機歷史: the older versions of the file, what is different from now, and 還原.</summary>
internal sealed class VersionsPanel : Border
{
    public const string PanelName = "WorkbenchVersions", ListName = "WorkbenchVersionsList", NoteName = "WorkbenchVersionsNote", RestoreName = "WorkbenchRestore", CloseName = "WorkbenchVersionsClose", DiffName = "WorkbenchDiff";
    private readonly WorkbenchViewModel _vm;
    private readonly TextBlock _title, _note;
    private readonly ListBox _list;
    private readonly LeafButton _restore;
    private readonly CodeEditor _diff;
    private readonly CodeArea _area = new();
    private readonly LineMarks _marks;
    private DocumentTab? _tab;
    private bool _history;
    private int _reading;
    private string? _stamp;          // of the file that the older version is compared with

    public VersionsPanel(WorkbenchViewModel vm, UiPrefs? prefs, bool english)
    {
        _vm = vm;
        Name = PanelName;
        IsVisible = false;
        this[!BackgroundProperty] = Leaf.Res("Card");
        _title = new TextBlock { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        _title[!TextBlock.ForegroundProperty] = Leaf.Res("Text");
        _note = new TextBlock { Name = NoteName, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 0, 12, 6), [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
        _note[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
        AutomationProperties.SetLiveSetting(_note, AutomationLiveSetting.Polite);
        _restore = new LeafButton(LeafButtonKind.Secondary, vm.T("workbench.restore"), "undo", prefs, english) { Name = RestoreName };
        _restore.Click += (_, _) => { if (_tab is { } tab && (_list!.SelectedItem as ListBoxItem)?.Tag is LocalHistoryEntry entry && _stamp is { } seen) _ = _vm.Restore(tab, entry, seen); };
        var close = new LeafButton(LeafButtonKind.Icon, vm.T("workbench.compare.close"), "close", prefs, english) { Name = CloseName };
        close.Click += (_, _) => _vm.Compare(null);
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8, Margin = new Thickness(12, 6), Children = { _title, _restore, close } };
        Grid.SetColumn(_restore, 1);
        Grid.SetColumn(close, 2);
        _list = new ListBox { Name = ListName, Width = 210, Background = Brushes.Transparent };
        AutomationProperties.SetName(_list, vm.T("workbench.history"));
        _list.SelectionChanged += (_, _) => { if ((_list.SelectedItem as ListBoxItem)?.Tag is LocalHistoryEntry entry) _ = ShowVersion(entry); };
        _diff = new CodeEditor(_area)
        {
            Name = DiffName, IsReadOnly = true, FlowDirection = FlowDirection.LeftToRight, FontFamily = CodeView.Font, [!Avalonia.Controls.Primitives.TemplatedControl.FontSizeProperty] = LeafType.Of(LeafMetrics.Small),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
        _diff.Options.EnableHyperlinks = _diff.Options.EnableEmailHyperlinks = false;
        _diff.TemplateApplied += (_, _) => _diff.SearchPanel?.Uninstall();
        _diff[!TemplatedControlBackground] = Leaf.Res("Card");
        _diff[!TemplatedControlForeground] = Leaf.Res("Text");
        _area[!AvaloniaEdit.Editing.TextArea.SelectionBrushProperty] = Leaf.Res("AccentSoft");
        _area.SelectionForeground = null;
        _area.Title = vm.T("workbench.compare");
        _marks = new LineMarks(() => Brush("DangerSoft"), () => Brush("SuccessSoft"));
        _area.TextView.BackgroundRenderers.Add(_marks);
        var body = new DockPanel { Children = { _list, _diff } };
        DockPanel.SetDock(_list, Dock.Left);
        var all = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*"), Children = { head, _note, body } };
        Grid.SetRow(_note, 1);
        Grid.SetRow(body, 2);
        Child = all;
    }

    private static readonly AvaloniaProperty TemplatedControlBackground = Avalonia.Controls.Primitives.TemplatedControl.BackgroundProperty,
        TemplatedControlForeground = Avalonia.Controls.Primitives.TemplatedControl.ForegroundProperty;

    private IBrush? Brush(string token) => this.TryFindResource(LeafColors.Key(token), ActualThemeVariant, out object? found) ? found as IBrush : null;
    internal string DiffText => _diff.Text;
    internal bool Busy { get; private set; }

    public void Show(WorkbenchCompare? what)
    {
        _reading++;
        IsVisible = what is not null;
        _tab = what?.Tab;
        if (what is null)
        {
            _list.Items.Clear();
            _diff.Document = new TextDocument();
            _marks.Kinds = [];
            _stamp = null;
            return;
        }
        _history = what.History;
        _title.Text = string.Format(CultureInfo.InvariantCulture, _vm.T(_history ? "workbench.history.of" : what.Title ?? "workbench.compare.of"), what.Tab.FileName);
        _list.IsVisible = _restore.IsVisible = _history;
        State();
        if (_history) _ = ShowList(what.Tab);
        else _ = ShowDiff(what.Before, what.After, _vm.T(what.Note ?? "workbench.compare.note"));
    }

    /// <summary>Whether a version can be put back now.</summary>
    public void State()
    {
        if (_tab is not { } tab || !_history) return;
        if (Busy)          // what is shown is not yet what would be put back
        {
            _restore.IsEnabled = false;
            return;
        }
        // another program has changed the file: other differences
        if (_stamp is not null && tab.File?.Stamp is { } stamp && stamp != _stamp && (_list.SelectedItem as ListBoxItem)?.Tag is LocalHistoryEntry shown)
        {
            _ = ShowVersion(shown);
            return;
        }
        string? problem = _vm.RestoreProblem(tab);
        _restore.IsEnabled = problem is null && _list.SelectedItem is not null;
        ToolTip.SetTip(_restore, problem is null ? null : _vm.T(problem));
        ToolTip.SetShowOnDisabled(_restore, true);
    }

    private async Task ShowList(DocumentTab tab)
    {
        int mine = ++_reading;
        _list.Items.Clear();
        _note.Text = _vm.T("workbench.reading");
        Busy = true;
        var versions = await _vm.Versions(tab);
        if (mine != _reading) return;
        Busy = false;
        foreach (var v in versions)
        {
            var item = new ListBoxItem { Tag = v, Content = new TextBlock { Text = v.FormattedLocalTime + "\n" + v.FormattedSize, FlowDirection = FlowDirection.LeftToRight } };
            AutomationProperties.SetName(item, v.FormattedLocalTime + ", " + v.FormattedSize);
            _list.Items.Add(item);
        }
        if (versions.Count > 0) _list.SelectedIndex = 0;
        else await ShowDiff("", "", _vm.T("workbench.history.none"));
    }

    private async Task ShowVersion(LocalHistoryEntry entry)
    {
        if (_tab is not { Document: { } document } tab) return;
        int mine = ++_reading;
        Busy = true;
        (string now, _stamp) = (document.Text, tab.File?.Stamp);
        _restore.IsEnabled = false;
        string? text = await _vm.Version(entry);
        if (mine != _reading) return;
        await ShowDiff(text ?? now, now, _vm.T(text is null ? "workbench.history.damaged" : "workbench.history.note"));
        State();
        if (text is null) _restore.IsEnabled = false;
    }

    private async Task ShowDiff(string before, string after, string note)
    {
        int mine = ++_reading;
        Busy = true;
        _note.Text = note;
        var diff = await Task.Run(() => LineDiff.Make(before, after));
        if (mine != _reading) return;
        Busy = false;
        _marks.Kinds = diff.Kinds;
        _diff.Document = new TextDocument(diff.Text);
        string count = diff.Added + diff.Removed == 0 ? before.Length + after.Length == 0 ? "" : _vm.T("workbench.compare.same")
            : string.Format(CultureInfo.CurrentCulture, _vm.T("workbench.compare.count"), diff.Removed, diff.Added);
        _note.Text = string.Join("  ", new[] { note, count, diff.Cut ? _vm.T("workbench.compare.cut") : "" }.Where(s => s.Length > 0));
        _area.Tell();
    }

    /// <summary>The colour behind lines that were removed or added; "-" and "+" are also in the text.</summary>
    internal sealed class LineMarks(Func<IBrush?> removed, Func<IBrush?> added) : IBackgroundRenderer
    {
        public IReadOnlyList<char> Kinds { get; set; } = [];
        public KnownLayer Layer => KnownLayer.Background;
        public void Draw(TextView view, DrawingContext drawing)
        {
            if (!view.VisualLinesValid) return;
            foreach (var line in view.VisualLines)
            {
                int i = line.FirstDocumentLine.LineNumber - 1;
                if (i >= Kinds.Count || Kinds[i] is not ('-' or '+')) continue;
                if ((Kinds[i] == '-' ? removed() : added()) is { } brush) drawing.FillRectangle(brush, new Rect(0, line.VisualTop - view.ScrollOffset.Y, view.Bounds.Width, line.Height));
            }
        }
    }
}
