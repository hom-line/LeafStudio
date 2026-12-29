using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>V1.0.0 X4 (spec _handoff/V100_X3X4_SPEC_zh_TW.md, the user 2026-12-29 「全部 A」): a thin bar under each drive of
/// 本機 in the left pane (X4-1 A), with only numbers beside it when the pointer rests on it: "312 GB / 430 GB", used of all
/// (X4-2 A: no words, so nothing to translate). The warning colour below 10 % free (X4-3 A). The sizes are read away from the
/// screen (X4-4 A); a drive that does not answer is shown with no bar.</summary>
public sealed partial class ExplorerPage
{
    public static class SpaceNames
    {
        public static string Bar(int drive) => Names.NavRow("drive", drive) + "_Space";
    }

    /// <summary>The drive's row with room for its bar under the name; the bar comes when the sizes are known.</summary>
    private void WithSpace(Button drive, string root, int index)
    {
        var bar = new Border
        {
            Name = SpaceNames.Bar(index), Height = 4, Margin = new Thickness(22, 3, 4, 1), CornerRadius = new CornerRadius(2),
            ClipToBounds = true, IsVisible = false, HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        if (drive.Content is Control was)
        {
            drive.Content = null;
            drive.Content = new StackPanel { Children = { was, bar } };
        }
        // the bar spans the row, not only the drive's name: the row's content sits on the left, as wide as its words, and the
        // tree puts the ▸ and the name side by side; the bar goes under both (from the ▸'s right edge) and as wide as the row
        drive.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        if (_vm.SpaceOf(root) is { } known) ShowSpace(drive, bar, known);
        _ = FillSpace(drive, bar, root);
    }

    private async Task FillSpace(Button drive, Border bar, string root)
    {
        var got = await _vm.SpaceRead(root);
        if (Dispatcher.UIThread.CheckAccess()) Show();
        else Dispatcher.UIThread.Post(Show);

        void Show()
        {
            if (got is { } s) ShowSpace(drive, bar, s);
            else
            {
                bar.IsVisible = false;
                ToolTip.SetTip(drive, null);
            }
        }
    }

    /// <summary>"312 GB / 430 GB": what is used, of all.</summary>
    public static string SpaceText((long Total, long Free) s) => ExplorerLister.Size(s.Total - s.Free) + " / " + ExplorerLister.Size(s.Total);

    public static bool SpaceLow((long Total, long Free) s) => s.Total > 0 && (double)s.Free / s.Total < ExplorerViewModel.SpaceLowShare;

    private static void ShowSpace(Button drive, Border bar, (long Total, long Free) s)
    {
        long used = Math.Clamp(s.Total - s.Free, 0, s.Total);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions { new(Math.Max(used, 0), GridUnitType.Star), new(Math.Max(s.Total - used, 0), GridUnitType.Star) } };
        var fill = new Border { Tag = SpaceLow(s) ? "Warn" : "Accent" };
        fill[!Border.BackgroundProperty] = Leaf.Res((string)fill.Tag);
        grid.Children.Add(fill);
        var rest = new Border();
        Grid.SetColumn(rest, 1);
        rest[!Border.BackgroundProperty] = Leaf.Res("Border");
        grid.Children.Add(rest);
        bar.Child = grid;
        bar.IsVisible = true;
        ToolTip.SetTip(drive, SpaceText(s));
    }
}
