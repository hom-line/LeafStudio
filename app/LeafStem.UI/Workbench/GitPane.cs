using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using DuplexScanPDF.Shell.UI.Design;
using LeafStem.Engine.Git;

namespace LeafStem.UI.Workbench;

/// <summary>S6.73 (G2 A): 版本控制 on the left: the branch, what is staged and what is not, the message and 「Commit」. Only while 允許執行程式 is
/// on (G1 A); off, it says so and offers to turn it on (the same question as the 終端機).</summary>
internal sealed class GitPane : DockPanel
{
    public const string StateName = "WorkbenchGitState", AllowName = "WorkbenchGitAllow", RefreshName = "WorkbenchGitRefresh", BranchName = "WorkbenchGitBranch",
        StagedName = "WorkbenchGitStaged", ChangedName = "WorkbenchGitChanged", MessageName = "WorkbenchGitMessage", CommitName = "WorkbenchGitCommit",
        ElsewhereName = "WorkbenchGitElsewhere", RowName = "WorkbenchGitRow_", StageName = "WorkbenchGitStage_";
    private readonly WorkbenchViewModel _vm;
    private readonly Func<string, string> _t;
    private readonly UiPrefs? _prefs;
    private readonly bool _english;
    private readonly TextBlock _state, _branch, _elsewhere, _stagedHead, _changedHead;
    private readonly LeafButton _allow, _refresh, _commit;
    private readonly StackPanel _staged, _changed, _body;
    private readonly TextBox _message;
    private bool _soon;
    private string? _shown;          // what the lists show: they are made again only when it changes

    public event Action<GitFileChange>? Chosen;

    public GitPane(WorkbenchViewModel vm, UiPrefs? prefs, bool english)
    {
        (_vm, _t, _prefs, _english) = (vm, vm.T, prefs, english);
        TextBlock Small(string name) => new() { Name = name, TextWrapping = TextWrapping.Wrap, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small), [!TextBlock.ForegroundProperty] = Leaf.Res("Muted") };
        _state = Small(StateName);
        AutomationProperties.SetLiveSetting(_state, AutomationLiveSetting.Polite);
        _allow = new LeafButton(LeafButtonKind.Primary, _t("workbench.run.allow"), null, prefs, english) { Name = AllowName, HorizontalAlignment = HorizontalAlignment.Left };
        _allow.Click += (_, _) => _ = _vm.AskToRun();
        _refresh = new LeafButton(LeafButtonKind.Secondary, _t("workbench.git.refresh"), null, prefs, english) { Name = RefreshName, HorizontalAlignment = HorizontalAlignment.Left };
        _refresh.Click += (_, _) => _ = _vm.RefreshGit();
        ToolTip.SetTip(_refresh, _t("workbench.git.refresh") + " (Ctrl+R)");
        _branch = new TextBlock { Name = BranchName, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, FlowDirection = FlowDirection.LeftToRight };
        _message = new TextBox { Name = MessageName, PlaceholderText = _t("workbench.git.message"), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 56, MaxHeight = 140, MaxLength = 4000 };
        AutomationProperties.SetName(_message, _t("workbench.git.message"));
        _commit = new LeafButton(LeafButtonKind.Primary, _t("workbench.git.commit"), null, prefs, english) { Name = CommitName, HorizontalAlignment = HorizontalAlignment.Left };
        _commit.Click += (_, _) => _ = Commit();
        _message.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.Control) return;
            e.Handled = true;
            _ = Commit();
        }, RoutingStrategies.Tunnel);
        _stagedHead = new TextBlock { FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) };
        _changedHead = new TextBlock { FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) };
        _staged = new StackPanel { Name = StagedName, Spacing = 1 };
        _changed = new StackPanel { Name = ChangedName, Spacing = 1 };
        _elsewhere = Small(ElsewhereName);
        _body = new StackPanel { Spacing = 6, Children = { _branch, _message, _commit, _stagedHead, _staged, _changedHead, _changed, _elsewhere } };
        var head = new StackPanel { Spacing = 6, Margin = new Thickness(8, 6), Children = { _state, _allow, _refresh } };
        SetDock(head, Dock.Top);
        Children.Add(head);
        var scroll = new ScrollViewer { Content = new Border { Padding = new Thickness(8, 0, 8, 8), Child = _body }, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Children.Add(scroll);
        AttachedToVisualTree += (_, _) => { _vm.Changed += OnChanged; Show(); };
        DetachedFromVisualTree += (_, _) => _vm.Changed -= OnChanged;
    }

    private void OnChanged(WorkbenchChange what)
    {
        if (what is not (WorkbenchChange.Git or WorkbenchChange.Folder) || _soon || !IsVisible) return;          // hidden: made when it is shown
        _soon = true;
        Dispatcher.UIThread.Post(() => { _soon = false; Show(); }, DispatcherPriority.Background);
    }

    /// <summary>For the tests and the page.</summary>
    internal void Show()
    {
        var git = _vm.Git;
        bool off = !_vm.RunAllowed;
        _state.Text = git is null ? _t(_vm.GitState is "" ? "workbench.git.reading" : _vm.GitState) : git.StatusNote == "no-commits" ? _t("workbench.git.first") : "";
        _state.IsVisible = _state.Text.Length > 0;
        _allow.IsVisible = off && _vm.Root is not null;
        _refresh.IsVisible = !off && _vm.Root is not null;
        _body.IsVisible = git is not null;
        if (git is null)
        {
            _staged.Children.Clear();
            _changed.Children.Clear();
            _shown = null;
            return;
        }
        string shown = _vm.Root + "\n" + git.BranchName + "\n" + git.UpstreamTracking + "\n" + _t("workbench.git") + "\n"
            + string.Join("\n", git.Changes.Select(c => (c.IsStaged ? "s" : "c") + c.StatusCode + c.FullPath + "<" + c.OldPath));
        if (shown == _shown) return;
        _shown = shown;
        _branch.Text = "⎇ " + git.BranchName + (string.IsNullOrEmpty(git.UpstreamTracking) ? "" : "  → " + git.UpstreamTracking);
        AutomationProperties.SetName(_branch, string.Format(CultureInfo.InvariantCulture, _t("workbench.git.branch"), git.BranchName));
        Fill(_staged, _stagedHead, _vm.GitChanges(staged: true), staged: true);
        Fill(_changed, _changedHead, _vm.GitChanges(staged: false), staged: false);
        int elsewhere = _vm.GitElsewhere;
        _elsewhere.Text = elsewhere > 0 ? string.Format(CultureInfo.InvariantCulture, _t("workbench.git.elsewhere"), elsewhere) : "";
        _elsewhere.IsVisible = elsewhere > 0;
    }

    private void Fill(StackPanel list, TextBlock head, IReadOnlyList<GitFileChange> changes, bool staged)
    {
        int all = _vm.GitCount(staged);
        head.Text = string.Format(CultureInfo.InvariantCulture, _t(staged ? "workbench.git.staged" : "workbench.git.changed"), all)
            + (all > changes.Count ? " " + string.Format(CultureInfo.InvariantCulture, _t("workbench.git.first.only"), changes.Count) : "");
        list.Children.Clear();
        if (changes.Count == 0)
        {
            list.Children.Add(new TextBlock { Text = _t(staged ? "workbench.git.staged.none" : "workbench.git.changed.none"), [!TextBlock.ForegroundProperty] = Leaf.Res("Muted"), TextWrapping = TextWrapping.Wrap });
            return;
        }
        int i = 0;
        foreach (var change in changes) list.Children.Add(Row(change, staged, i++));
    }

    /// <summary>One file: its letter (修改、新增…), its name; a click compares it with HEAD; + stages it, − takes it out.</summary>
    private Control Row(GitFileChange change, bool staged, int index)
    {
        string kind = Kind(change.StatusCode);
        string name = Path.GetFileName(change.RelativePath);
        string folder = Path.GetDirectoryName(change.RelativePath.Replace('/', Path.DirectorySeparatorChar)) ?? "";
        var letter = new TextBlock { Text = change.StatusCode, Width = 22, FontFamily = CodeView.Font, VerticalAlignment = VerticalAlignment.Center, [!TextBlock.ForegroundProperty] = Leaf.Res(change.StatusCode is "U" ? "Warn" : "Accent") };
        ToolTip.SetTip(letter, kind);
        var text = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight,
            Inlines = [new Avalonia.Controls.Documents.Run(name), new Avalonia.Controls.Documents.Run(folder.Length > 0 ? "  " + folder : "") { [!Avalonia.Controls.Documents.TextElement.ForegroundProperty] = Leaf.Res("Muted") }] };
        var open = new Button { Name = RowName + (staged ? "s" : "c") + index, Content = new DockPanel { Children = { letter, text } }, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, MinHeight = 28, Padding = new Thickness(4, 2) };
        DockPanel.SetDock(letter, Dock.Left);
        AutomationProperties.SetName(open, string.Format(CultureInfo.InvariantCulture, _t("workbench.git.row"), change.RelativePath, kind));
        ToolTip.SetTip(open, change.RelativePath + "\n" + _t("workbench.git.row.hint"));
        open.Click += (_, _) => Chosen?.Invoke(change);
        var stage = new Button { Name = StageName + (staged ? "s" : "c") + index, Content = staged ? "−" : "+", MinWidth = 28, MinHeight = 28, Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Center };
        string tip = _t(staged ? "workbench.git.unstage" : "workbench.git.stage");
        AutomationProperties.SetName(stage, tip + " " + change.RelativePath);
        ToolTip.SetTip(stage, tip);
        stage.Click += async (_, _) =>
        {
            stage.IsEnabled = false;
            await _vm.Stage(change, !staged);
            stage.IsEnabled = true;
        };
        var row = new DockPanel { Children = { stage, open } };
        DockPanel.SetDock(stage, Dock.Right);
        return row;
    }

    private string Kind(string code) => _t(code switch
    {
        "M" => "workbench.git.kind.m", "A" => "workbench.git.kind.a", "D" => "workbench.git.kind.d", "R" => "workbench.git.kind.r", "C" => "workbench.git.kind.c",
        "U" => "workbench.git.kind.u", "??" => "workbench.git.kind.new", "T" => "workbench.git.kind.t", _ => "workbench.git.kind.other",
    });

    private async Task Commit()
    {
        _commit.IsEnabled = false;
        try
        {
            string asked = _message.Text ?? "";
            string? problem = await _vm.Commit(asked);
            if (problem is null)
            {
                if (_message.Text == asked) _message.Text = "";          // a new message typed meanwhile stays
            }
            else if (problem is not ("workbench.git.cancelled" or "workbench.git.failed")) _vm.Say(_t(problem));
        }
        finally { _commit.IsEnabled = true; }
    }

    internal void FocusMessage() => _message.Focus();
}
