using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace DuplexScanPDF.Shell.UI.Design;

/// <summary>S6.27 (V2 A): a part of a details column: a heading that opens and closes it, with a short summary beside
/// the title while it is closed. The owner decides whether it is open; an empty one is only its heading. The body is
/// always in the tree, so its lists keep their state.</summary>
public sealed class LeafSection : StackPanel
{
    private readonly string _title, _openWord, _closedWord;
    private readonly TextBlock _chevron, _summary;
    private readonly StackPanel _body;

    public LeafSection(string name, string title, string openWord, string closedWord, params Control[] body)
    {
        Name = name;
        Spacing = 4;
        (_title, _openWord, _closedWord) = (title, openWord, closedWord);
        _chevron = Text("▸", "Muted");
        _chevron.Width = 16;
        var head = Text(title, "Text");
        head.FontWeight = FontWeight.SemiBold;
        head[!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Body);
        _summary = Text("", "Muted");
        _summary.Name = name + "Summary";
        _summary.Margin = new Thickness(8, 0, 0, 0);
        _summary.TextTrimming = TextTrimming.CharacterEllipsis;
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*") };
        Grid.SetColumn(head, 1);
        Grid.SetColumn(_summary, 2);
        row.Children.AddRange([_chevron, head, _summary]);
        Header = new Button
        {
            Name = name + "Header", Content = row, MinHeight = 36, Padding = new Thickness(6, 4), Background = Brushes.Transparent,
            BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(LeafMetrics.RowRadius),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        Header.Click += (_, _) => Toggled?.Invoke(!IsOpen);
        _body = new StackPanel { Name = name + "Body", Spacing = 6, IsVisible = false };
        _body.Children.AddRange(body);
        Children.Add(Header);
        Children.Add(_body);
    }

    public Button Header { get; }
    public bool IsOpen => _body.IsVisible;
    public string Summary => _summary.Text ?? "";

    /// <summary>The heading was pressed; the value is what the user wants (open or closed).</summary>
    public event Action<bool>? Toggled;

    public void Show(bool any, bool open, string summary)
    {
        _body.IsVisible = any && open;
        _chevron.Text = IsOpen ? "▾" : "▸";
        _chevron.Opacity = any ? 1 : 0;
        Header.IsHitTestVisible = Header.Focusable = any;
        _summary.Text = IsOpen ? "" : summary;
        AutomationProperties.SetName(Header, _title + (summary.Length > 0 ? ", " + summary : "") + (any ? ", " + (IsOpen ? _openWord : _closedWord) : ""));
        ToolTip.SetTip(Header, summary.Length > 0 ? summary : null);
    }

    private static TextBlock Text(string text, string token)
    {
        var t = new TextBlock { Text = text, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small), VerticalAlignment = VerticalAlignment.Center };
        t[!TextBlock.ForegroundProperty] = Leaf.Res(token);
        return t;
    }
}
