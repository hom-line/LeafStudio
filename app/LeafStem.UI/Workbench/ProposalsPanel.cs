using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using DuplexScanPDF.Shell.UI.Design;

namespace LeafStem.UI.Workbench;

/// <summary>S6.83b (spec 5, I4 A): AI 提案: the changes AI programs proposed for files of this folder, each as before and after (the way
/// 本機歷史 shows a version), with 同意 and 不同意. Nothing comes up by itself: the button and the marks in the tree say that one waits.</summary>
internal sealed class ProposalsPanel : Border
{
    public const string PanelName = "WorkbenchAi", ListName = "WorkbenchAiList", NoteName = "WorkbenchAiNote", AcceptName = "WorkbenchAiAccept", RefuseName = "WorkbenchAiRefuse",
        CloseName = "WorkbenchAiClose", DiffName = "WorkbenchAiDiff";
    private readonly WorkbenchViewModel _vm;
    private readonly TextBlock _title, _note;
    private readonly ListBox _list;
    private readonly LeafButton _accept, _refuse;
    private readonly CodeEditor _diff;
    private readonly CodeArea _area = new();
    private readonly VersionsPanel.LineMarks _marks;
    private int _reading;
    private bool _outdated, _gone;

    public ProposalsPanel(WorkbenchViewModel vm, UiPrefs? prefs, bool english)
    {
        _vm = vm;
        Name = PanelName;
        IsVisible = false;
        this[!BackgroundProperty] = Leaf.Res("Card");
        _title = new TextBlock { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Text = vm.T("workbench.ai.title") };
        _title[!TextBlock.ForegroundProperty] = Leaf.Res("Text");
        _note = new TextBlock { Name = NoteName, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 0, 12, 6), [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
        _note[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
        AutomationProperties.SetLiveSetting(_note, AutomationLiveSetting.Polite);
        _accept = new LeafButton(LeafButtonKind.Primary, vm.T("workbench.ai.accept"), "save", prefs, english) { Name = AcceptName };
        _accept.Click += async (_, _) =>
        {
            if (Chosen is not { } p) return;
            Busy = true;
            State();
            try { await _vm.Accept(p); }
            finally
            {
                Busy = false;
                State();
            }
        };
        _refuse = new LeafButton(LeafButtonKind.Secondary, vm.T("workbench.ai.refuse"), "close", prefs, english) { Name = RefuseName };
        _refuse.Click += (_, _) => { if (Chosen is { } p && !Busy) _vm.Refuse(p); };
        var close = new LeafButton(LeafButtonKind.Icon, vm.T("workbench.compare.close"), "close", prefs, english) { Name = CloseName };
        close.Click += (_, _) => _vm.ShowProposals(false);
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto"), ColumnSpacing = 8, Margin = new Thickness(12, 6), Children = { _title, _refuse, _accept, close } };
        Grid.SetColumn(_refuse, 1);
        Grid.SetColumn(_accept, 2);
        Grid.SetColumn(close, 3);
        _list = new ListBox { Name = ListName, Width = 230, Background = Brushes.Transparent };
        AutomationProperties.SetName(_list, vm.T("workbench.ai.list"));
        _list.SelectionChanged += (_, _) => { if (Chosen is { } p) _ = ShowOne(p); };
        _diff = new CodeEditor(_area)
        {
            Name = DiffName, IsReadOnly = true, FlowDirection = FlowDirection.LeftToRight, FontFamily = CodeView.Font, [!Avalonia.Controls.Primitives.TemplatedControl.FontSizeProperty] = LeafType.Of(LeafMetrics.Small),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
        _diff.Options.EnableHyperlinks = _diff.Options.EnableEmailHyperlinks = false;
        _diff.TemplateApplied += (_, _) => _diff.SearchPanel?.Uninstall();
        _diff[!Avalonia.Controls.Primitives.TemplatedControl.BackgroundProperty] = Leaf.Res("Card");
        _diff[!Avalonia.Controls.Primitives.TemplatedControl.ForegroundProperty] = Leaf.Res("Text");
        _area[!AvaloniaEdit.Editing.TextArea.SelectionBrushProperty] = Leaf.Res("AccentSoft");
        _area.SelectionForeground = null;
        _area.Title = vm.T("workbench.ai.title");
        _marks = new VersionsPanel.LineMarks(() => Brush("DangerSoft"), () => Brush("SuccessSoft"));
        _area.TextView.BackgroundRenderers.Add(_marks);
        var body = new DockPanel { Children = { _list, _diff } };
        DockPanel.SetDock(_list, Dock.Left);
        var all = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*"), Children = { head, _note, body } };
        Grid.SetRow(_note, 1);
        Grid.SetRow(body, 2);
        Child = all;
    }

    private IBrush? Brush(string token) => this.TryFindResource(LeafColors.Key(token), ActualThemeVariant, out object? found) ? found as IBrush : null;
    private AiProposal? Chosen => (_list.SelectedItem as ListBoxItem)?.Tag as AiProposal;
    internal string DiffText => _diff.Text;
    internal bool Busy { get; private set; }

    /// <summary>What the view model has now: shown or not, and its list (the one chosen stays chosen).</summary>
    public void Show()
    {
        IsVisible = _vm.ShowingProposals;
        if (!IsVisible)
        {
            _reading++;
            _list.Items.Clear();
            _diff.Document = new TextDocument();
            _marks.Kinds = [];
            return;
        }
        Guid? was = Chosen?.Id;
        var now = _vm.Proposals;
        // S6.LH5 (G5 A): Leaf Chat's turn card asked for one of them
        if (_vm.WantedProposal is { } wanted)
        {
            _vm.WantedProposal = null;
            was = wanted;
        }
        if (_list.Items.OfType<ListBoxItem>().Select(i => ((AiProposal)i.Tag!).Id).SequenceEqual(now.Select(p => p.Id)))
        {
            int there = now.ToList().FindIndex(p => p.Id == was);
            if (there >= 0 && _list.SelectedIndex != there) _list.SelectedIndex = there;
            return;
        }
        _list.Items.Clear();
        foreach (var p in now)
        {
            string when = p.Made.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
            var item = new ListBoxItem { Tag = p, Content = new TextBlock { Text = Path.GetFileName(p.Path) + "\n" + p.Program + "  " + when, TextTrimming = TextTrimming.CharacterEllipsis } };
            AutomationProperties.SetName(item, Path.GetFileName(p.Path) + ", " + p.Program + ", " + when);
            ToolTip.SetTip(item, p.Path + (p.Why.Length > 0 ? "\n" + p.Why : ""));
            _list.Items.Add(item);
        }
        int at = now.ToList().FindIndex(p => p.Id == was);
        _list.SelectedIndex = at >= 0 ? at : now.Count > 0 ? 0 : -1;
        State();
    }

    /// <summary>Whether 同意 and 不同意 can be pressed now.</summary>
    public void State()
    {
        var p = Chosen;
        string? problem = p is null ? null : _outdated ? "workbench.ai.outdated" : _gone ? "workbench.ai.gone" : _vm.AcceptProblem(p);
        _accept.IsEnabled = p is not null && !Busy && problem is null;
        _refuse.IsEnabled = p is not null && !Busy;
        ToolTip.SetTip(_accept, problem is null ? null : _vm.T(problem));
        ToolTip.SetShowOnDisabled(_accept, true);
    }

    private async Task ShowOne(AiProposal p)
    {
        int mine = ++_reading;
        Busy = true;
        State();
        _note.Text = _vm.T("workbench.reading");
        var (now, after, outdated) = await _vm.ProposalText(p);
        if (mine != _reading) return;
        (_outdated, _gone) = (outdated, after is null);
        var diff = await Task.Run(() => LineDiff.Make(now ?? "", after ?? now ?? ""));
        if (mine != _reading) return;
        Busy = false;
        _marks.Kinds = diff.Kinds;
        _diff.Document = new TextDocument(diff.Text);
        string who = string.Format(CultureInfo.CurrentCulture, _vm.T("workbench.ai.who"), p.Program, Path.GetFileName(p.Path)) + (p.BaseStamp is null ? "  " + _vm.T("workbench.ai.new") : "");
        string count = string.Format(CultureInfo.CurrentCulture, _vm.T("workbench.compare.count"), diff.Removed, diff.Added);
        string state = after is null ? _vm.T("workbench.ai.gone") : outdated ? _vm.T("workbench.ai.outdated") : "";
        _note.Text = string.Join("  ", new[] { who, p.Why, count, diff.Cut ? _vm.T("workbench.compare.cut") : "", state }.Where(s => s.Length > 0));
        _area.Tell();
        State();
    }
}
