using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using AvaloniaEdit.Editing;
using DuplexScanPDF.Shell.UI.Design;

namespace LeafStem.UI.Workbench;

/// <summary>S6.64: two columns side by side (Ctrl+\). The text that is written in is always in <see cref="_code"/>: when the other column is
/// clicked, the two views change places on the screen and the tabs change columns, so what is seen stays where it was.</summary>
public sealed partial class WorkbenchPage
{
    public static class ColumnNames
    {
        public const string Pair = "WorkbenchColumns", Main = "WorkbenchColumnMain", Other = "WorkbenchColumnOther", OtherEditor = "WorkbenchOtherEditor",
            MainHead = "WorkbenchColumnMainHead", OtherHead = "WorkbenchColumnOtherHead", Split = "WorkbenchColumnSplit";
    }

    private CodeView _peer = null!;
    private Grid _pair = null!;
    private DockPanel _mainColumn = null!, _peerColumn = null!;
    private TextBlock _mainHead = null!, _peerHead = null!;
    private GridSplitter _columnSplit = null!;

    internal CodeView Peer => _peer;

    /// <summary>S6.82: the lines chosen in the column being worked in, for an AI program's leaf_now.</summary>
    /// (Codex review: the column being worked in always shows _code; _peer is the other file.)
    public (int First, int Last)? ChosenLines => _vm.Active is null ? null : _code.ChosenLines;

    /// <summary>The place of the text: one column, or two.</summary>
    private Grid Pair(Control body)
    {
        _peer = new CodeView(_vm.T) { Passive = true, Where = _ => _vm.OtherPlace };
        _peer.Editor.Name = ColumnNames.OtherEditor;
        _peer.HunksFor = HunksFor;          // S6.73: the marks are only where that tab is the one shown here too
        _peer.TestsFor = TestsFor;          // S6.74
        _peer.TestMarks.Chosen += test => _ = RunMarked(test);
        _peer.Editor.TextChanged += (_, _) => TypedTests(_peer);
        _peer.GitMarks.Chosen += (hunk, place) => ShowHunk(_peer, hunk, place);
        _peer.AddHandler(PointerPressedEvent, OnPeerPressed, RoutingStrategies.Tunnel);
        _mainHead = Head(ColumnNames.MainHead, "Accent");
        _peerHead = Head(ColumnNames.OtherHead, "Muted");
        _peerHead.Cursor = new Cursor(StandardCursorType.Hand);
        _peerHead.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            OtherColumn(null);
        };
        _mainColumn = Column(ColumnNames.Main, _mainHead, body);
        _peerColumn = Column(ColumnNames.Other, _peerHead, _peer);
        _columnSplit = new GridSplitter { Name = ColumnNames.Split, Width = 5, ResizeDirection = GridResizeDirection.Columns };
        _columnSplit[!BackgroundProperty] = Leaf.Res("Border");
        AutomationProperties.SetName(_columnSplit, _vm.T("workbench.columns.split"));
        _pair = new Grid { Name = ColumnNames.Pair, ColumnDefinitions = new ColumnDefinitions("*,Auto,*"), Children = { _mainColumn, _columnSplit, _peerColumn } };
        _pair.ColumnDefinitions[0].MinWidth = _pair.ColumnDefinitions[2].MinWidth = 120;
        Grid.SetColumn(_columnSplit, 1);
        return _pair;

        static DockPanel Column(string name, TextBlock head, Control inside)
        {
            var bar = new Border { Padding = new Thickness(10, 3), Child = head };
            bar[!Border.BackgroundProperty] = Leaf.Res("Bar");
            DockPanel.SetDock(bar, Dock.Top);
            return new DockPanel { Name = name, Children = { bar, inside } };
        }
    }

    /// <summary>S6.64: a path in a right-to-left window is still read left to right.</summary>
    internal static TextBlock? PathTip(string? path) => path is null ? null : new TextBlock { Text = path, FlowDirection = FlowDirection.LeftToRight };

    private static TextBlock Head(string name, string colour)
    {
        var head = new TextBlock { Name = name, TextTrimming = TextTrimming.CharacterEllipsis, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
        head[!TextBlock.ForegroundProperty] = Leaf.Res(colour);
        return head;
    }

    /// <summary>Puts the columns where they belong, and the other column's text in it.</summary>
    private int _swaps;
    private DocumentTab? _peerTab;

    private void ShowColumns()
    {
        bool two = _vm.Other is not null;
        _peerColumn.IsVisible = _columnSplit.IsVisible = two;
        ((Control)_mainHead.Parent!).IsVisible = two;
        Grid.SetColumn(_mainColumn, two && _vm.RightActive ? 2 : 0);
        Grid.SetColumnSpan(_mainColumn, two ? 1 : 3);
        Grid.SetColumn(_peerColumn, _vm.RightActive ? 0 : 2);
        if (!two)
        {
            _peer.Clear();
            _peerTab = null;
            return;
        }
        var other = _vm.Other!;
        string Said(string key, DocumentTab tab) => string.Format(CultureInfo.InvariantCulture, _vm.T(key), (tab.Dirty ? "● " : "") + tab.FileName);
        _mainHead.Text = _vm.Active is { } active ? Said("workbench.column.here", active) : "";
        _peerHead.Text = Said("workbench.column.there", other);
        AutomationProperties.SetName(_mainColumn, _mainHead.Text);
        AutomationProperties.SetName(_peerColumn, _peerHead.Text);
        ToolTip.SetTip(_peerHead, PathTip(other.FullPath));
        bool swapped = _swaps != _vm.Swaps, another = !ReferenceEquals(_peerTab, other);
        _swaps = _vm.Swaps;
        _peerTab = other;
        if (swapped && _vm.Active is { Document: not null } written && _code.IsVisible) _code.ShowAgain(written);          // the same file: the places were exchanged
        if (other.Document is null) _peer.Clear();
        else if (swapped || another) _peer.ShowAgain(other);
        else _peer.Show(other);
    }

    /// <summary>Ctrl+\: where the reader is now is what the new column begins with.</summary>
    private void SwitchColumns()
    {
        _code.Remember();
        _vm.SwitchColumns();
        if (_code.IsEffectivelyVisible) _code.FocusText();
    }

    /// <summary>The other column becomes the one that is written in; <paramref name="offset"/>: where it was clicked.</summary>
    private void OtherColumn(int? offset)
    {
        if (_vm.Other is null || _vm.Asking is not null || _vm.Comparing is not null) return;          // the history lies over the text
        if (_vm.Other is { Preview: true } next) _vm.SetPreview(next, false);          // its text is written in: first it is shown
        _code.Remember();
        _peer.Remember();
        _vm.OtherColumn();
        _find.TextChanged();          // the places found were the other column's
        if (offset is { } at && _code.Editor.Document is { } doc) _code.Editor.CaretOffset = Math.Clamp(at, 0, doc.TextLength);
        if (_code.IsEffectivelyVisible) _code.FocusText();
    }

    private void OnPeerPressed(object? sender, PointerPressedEventArgs e)
    {
        // the scroll bars of the other column stay its own
        if (e.Source is not Visual { } hit || hit.FindAncestorOfType<TextArea>(includeSelf: true) is null || _vm.Comparing is not null) return;
        if (hit.FindAncestorOfType<TestMargin>(includeSelf: true) is not null) return;          // codex674b #16: a test's mark runs it
        e.Handled = true;
        int? offset = _peer.Editor.GetPositionFromPoint(e.GetPosition(_peer.Editor)) is { } place && _peer.Editor.Document is { } doc ? doc.GetOffset(place.Location) : null;
        OtherColumn(offset);
    }
}
