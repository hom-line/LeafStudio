using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using DuplexScanPDF.Shell.UI.Design;

namespace LeafStem.UI.Workbench;

/// <summary>S6.80 (V1 A): what a .zip holds: 名稱, 大小, 壓縮後, 日期. Nothing in it is opened or run; one file can be taken out
/// (解開這個檔案…), into a folder of the one that is open. Ctrl+C copies the rows chosen.</summary>
internal sealed class ZipView : DockPanel
{
    public const string ViewName = "WorkbenchZip", ListName = "WorkbenchZipList", OutName = "WorkbenchZipOut", CountName = "WorkbenchZipCount";

    private readonly Func<string, string> _t;
    private readonly ListBox _list;
    private readonly LeafButton _out;
    private readonly TextBlock _count;
    private ZipListing? _shown;

    /// <summary>解開這個檔案… was chosen for one row.</summary>
    public event Action<ZipItem>? TakeOut;

    public ZipView(Func<string, string> t, UiPrefs? prefs, bool english)
    {
        _t = t;
        Name = ViewName;
        AutomationProperties.SetName(this, t("workbench.zip"));
        _out = new LeafButton(LeafButtonKind.Secondary, t("workbench.zip.out"), prefs: prefs, english: english) { Name = OutName, IsEnabled = false };
        _out.Click += (_, _) => { if (_list?.SelectedItem is ZipItem item) TakeOut?.Invoke(item); };
        _count = new TextBlock { Name = CountName, VerticalAlignment = VerticalAlignment.Center, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
        _count[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
        AutomationProperties.SetLiveSetting(_count, AutomationLiveSetting.Polite);
        var bar = new WrapPanel { ItemSpacing = 8, LineSpacing = 4, Margin = new Thickness(12, 6), Children = { _out, _count } };
        SetDock(bar, Dock.Top);
        var head = Row(t("workbench.zip.name"), t("workbench.zip.size"), t("workbench.zip.packed"), t("workbench.zip.when"));
        head.Margin = new Thickness(16, 2, 16, 2);
        foreach (var cell in head.Children.OfType<TextBlock>()) cell.FontWeight = FontWeight.SemiBold;
        var headBox = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = head };
        headBox[!Border.BorderBrushProperty] = Leaf.Res("Border");
        SetDock(headBox, Dock.Top);
        _list = new ListBox
        {
            Name = ListName, Background = Brushes.Transparent, SelectionMode = SelectionMode.Multiple,
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
            ItemTemplate = new FuncDataTemplate<ZipItem?>((item, _) => item is null ? new TextBlock()
                : Row(item.Name, item.Folder ? "" : FileViewers.Size(item.Size), item.Folder ? "" : FileViewers.Size(item.Packed), When(item.When))),
        };
        AutomationProperties.SetName(_list, t("workbench.zip"));
        _list.SelectionChanged += (_, _) => _out.IsEnabled = _list.SelectedItems?.Count == 1 && _list.SelectedItem is ZipItem { Folder: false };
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.C && e.KeyModifiers.HasFlag(KeyModifiers.Control) && CopyText() is { Length: > 0 } text)
            {
                e.Handled = true;
                _ = TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(text);
            }
        };
        Children.Add(bar);
        Children.Add(headBox);
        Children.Add(_list);
    }

    // for the tests
    public ZipListing? Shown => _shown;
    public ListBox List => _list;
    public string Count => _count.Text ?? "";

    public void Show(ZipListing listing)
    {
        _shown = listing;
        _list.ItemsSource = listing.Items;
        _count.Text = listing.Total > listing.Items.Count
            ? string.Format(CultureInfo.InvariantCulture, _t("workbench.zip.more"), listing.Total, listing.Items.Count)
            : string.Format(CultureInfo.InvariantCulture, _t("workbench.zip.count"), listing.Total);
    }

    public void Clear()
    {
        _shown = null;
        _list.ItemsSource = null;
    }

    /// <summary>The rows chosen, a tab between the cells.</summary>
    public string CopyText() => string.Join("\n", (_list.SelectedItems?.OfType<ZipItem>() ?? []).Select(i =>
        string.Join('\t', i.Name, i.Size.ToString(CultureInfo.InvariantCulture), i.Packed.ToString(CultureInfo.InvariantCulture), When(i.When))));

    private static string When(DateTimeOffset when) => when.Year < 1981 ? "" : when.LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static Grid Row(string name, string size, string packed, string when)
    {
        TextBlock Cell(string text, int column, bool right)
        {
            var cell = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 12, 0), TextAlignment = right ? TextAlignment.Right : TextAlignment.Left };
            Grid.SetColumn(cell, column);
            return cell;
        }
        return new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,100,100,140"),
            Children = { Cell(name, 0, false), Cell(size, 1, true), Cell(packed, 2, true), Cell(when, 3, false) },
        };
    }
}
