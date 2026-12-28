using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using DuplexScanPDF.Shell.UI.Design;
using LeafStem.Engine.Git;

namespace LeafStem.UI.Workbench;

/// <summary>S6.73: what the page shows of 版本控制: the marks beside the lines, a block with 還原這一塊, the note under the text.</summary>
public sealed partial class WorkbenchPage
{
    private Flyout? _hunkFlyout;

    /// <summary>The blocks to mark in a view showing <paramref name="tab"/>: none while it has changes that are not saved (G3 A).</summary>
    private IReadOnlyList<GitLineDiffHunk> HunksFor(DocumentTab? tab) =>
        tab is not null && ReferenceEquals(tab, _vm.HunksOf) && !tab.Dirty ? _vm.Hunks : [];

    private void ShowGit()
    {
        _code.RedrawGit();
        _peer.RedrawGit();
        bool old = _vm.HunksOld;
        _gitNote.Text = old ? _vm.T("workbench.git.old") : "";
        _gitNote.IsVisible = old;
        if (_hunkFlyout is { IsOpen: true } && (_vm.Active is null || HunksFor(_vm.Active).Count == 0)) _hunkFlyout.Hide();
    }

    /// <summary>Opens the file and shows it beside what HEAD has.</summary>
    private async Task CompareHead(GitFileChange change)
    {
        string? problem = await _vm.CompareHead(change);
        if (problem is not null) _vm.Say(_vm.T(problem));
    }

    private async Task CompareActiveHead()
    {
        if (_vm.Active is { } tab && _vm.GitChangeOf(tab) is { } change) await CompareHead(change);
    }

    /// <summary>Alt+F5, Shift+Alt+F5: to the next or the one before.</summary>
    private void StepHunk(int step)
    {
        var hunks = HunksFor(_vm.Active);
        if (hunks.Count == 0 || _vm.Active?.Document is not { } document) return;
        int line = _code.Line;
        var next = step > 0 ? hunks.FirstOrDefault(h => h.StartLine > line) ?? hunks[0] : hunks.LastOrDefault(h => h.EndLine < line) ?? hunks[^1];
        int at = Math.Clamp(next.StartLine, 1, document.LineCount);
        _code.GoTo(document.GetLineByNumber(at).Offset, 0);
        _code.FocusText();
    }

    /// <summary>What a block was, and 還原這一塊 (G4 A): it only changes the text; it is saved as always.</summary>
    internal void ShowHunk(CodeView view, GitLineDiffHunk hunk, Rect? place = null)
    {
        if (view.Shown is not { } tab) return;
        var t = _vm.T;
        string what = string.Format(CultureInfo.InvariantCulture, t(hunk.Kind switch
        {
            GitLineDiffKind.Added => "workbench.git.hunk.added", GitLineDiffKind.Modified => "workbench.git.hunk.changed", _ => "workbench.git.hunk.deleted",
        }), hunk.StartLine, hunk.EndLine, hunk.OriginalLines.Count);
        var lines = hunk.OriginalLines.Take(30).Select(l => l.TrimEnd('\r')).Select(l => l.Length > 300 ? l[..300] + " …" : l).ToList();
        if (hunk.OriginalLines.Count > 30) lines.Add("… " + (hunk.OriginalLines.Count - 30));
        var old = new TextBlock
        {
            Text = lines.Count == 0 ? t("workbench.git.hunk.none") : string.Join("\n", lines), FontFamily = CodeView.Font, FlowDirection = FlowDirection.LeftToRight,
            TextWrapping = TextWrapping.NoWrap, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small),
        };
        var oldBox = new Border { Padding = new Thickness(8, 6), CornerRadius = new CornerRadius(4), MaxHeight = 300, [!Border.BackgroundProperty] = Leaf.Res("Page"),
            Child = new ScrollViewer { Content = old, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto } };
        AutomationProperties.SetName(oldBox, t("workbench.git.hunk.was"));
        string? problem = view.Passive ? "workbench.git.revert.column" : _vm.RevertProblem(tab);
        var note = new TextBlock { Name = Names.HunkProblem, Text = problem is null ? "" : t(problem), IsVisible = problem is not null, TextWrapping = TextWrapping.Wrap, MaxWidth = 420,
            [!TextBlock.ForegroundProperty] = Leaf.Res("Muted") };
        var revert = new LeafButton(LeafButtonKind.Secondary, t("workbench.git.revert"), "undo", _prefs, _english) { Name = Names.HunkRevert, IsEnabled = problem is null, HorizontalAlignment = HorizontalAlignment.Left };
        var flyout = new Flyout
        {
            // beside the mark (the margin is as tall as the text)
            Placement = PlacementMode.RightEdgeAlignedTop, ShowMode = FlyoutShowMode.Standard,
            VerticalOffset = (place ?? view.GitMarks.Places().FirstOrDefault(p => ReferenceEquals(p.Hunk, hunk)).Place).Top,
            Content = new StackPanel { Name = Names.Hunk, Spacing = 8, MaxWidth = 560, Children = { new TextBlock { Text = what, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap }, oldBox, revert, note } },
        };
        revert.Click += (_, _) =>
        {
            string? why = _vm.RevertHunk(tab, hunk);
            if (why is not null)
            {
                note.Text = t(why);
                note.IsVisible = true;
                return;
            }
            flyout.Hide();
            _vm.Say(t("workbench.git.reverted"));
            if (_code.IsEffectivelyVisible) _code.FocusText();
        };
        _hunkFlyout?.Hide();
        _hunkFlyout = flyout;
        flyout.ShowAt(view.GitMarks);
    }

    /// <summary>For the tests: the block's card while it is open.</summary>
    internal Flyout? HunkCard => _hunkFlyout;
}
