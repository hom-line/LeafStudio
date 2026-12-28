using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.Records;

/// <summary>S4.13a: small builders shared by the history page, the help page and the small windows (Leaf look).</summary>
internal static class RecordsUi
{
    public static TextBlock Label(string name, string text = "", double size = LeafMetrics.Body, bool wrap = false, string token = "Text")
    {
        var label = new TextBlock
        {
            Name = name.Length > 0 ? name : null, Text = text, [!TextBlock.FontSizeProperty] = LeafType.Of(size), VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        };
        label[!TextBlock.ForegroundProperty] = Leaf.Res(token);
        return label;
    }

    /// <summary>S6.31 (D2 A): a list's picture. Its meaning is in the row's own text, so it is not read out and has no tip.</summary>
    public static LeafIcon Icon(string glyph, double size = 16, string token = "Muted")
    {
        var icon = new LeafIcon { Glyph = glyph, Width = size, Height = size, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
        icon[!LeafIcon.ForegroundProperty] = Leaf.Res(token);
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
        ToolTip.SetTip(icon, null);
        return icon;
    }

    /// <summary>A picture, then the text in what is left of the width.</summary>
    public static Grid WithIcon(string glyph, Control text, double size = 16, string token = "Muted")
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8 };
        Grid.SetColumn(text, 1);
        row.Children.Add(Icon(glyph, size, token));
        row.Children.Add(text);
        return row;
    }

    /// <summary>S6.32 (N1 A): a row with its state's picture in front. Read out with the state's words.</summary>
    public static Grid WithStatus(StatusIcon icon, Control text, string name)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8, Background = Brushes.Transparent };
        Grid.SetColumn(text, 1);
        row.Children.Add(icon);
        row.Children.Add(text);
        AutomationProperties.SetName(row, name);
        return row;
    }

    public static LeafButton Button(string name, string text, LeafButtonKind kind, UiPrefs? prefs, bool english, Action action, string? tip = null, string? glyph = null)
    {
        var button = new LeafButton(kind, text, glyph, prefs, english) { Name = name };
        if (tip is not null) ToolTip.SetTip(button, tip);
        button.Click += (_, _) => action();
        return button;
    }

    public static CheckBox Check(string name, string text)
    {
        var box = new CheckBox { Name = name, Content = Label("", text, wrap: true), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(box, text);
        return box;
    }

    /// <summary>Selectable, read-only text that wraps (long texts scroll with their parent).</summary>
    public static SelectableTextBlock LongText(string name, string text)
    {
        var t = new SelectableTextBlock { Name = name, Text = text, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Body), TextWrapping = TextWrapping.Wrap };
        t[!TextBlock.ForegroundProperty] = Leaf.Res("Text");
        return t;
    }

    public static StackPanel Row(params Control[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var c in children) row.Children.Add(c);
        return row;
    }

    public static WrapPanel Wrap(params Control[] children)
    {
        var row = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };
        foreach (var c in children) row.Children.Add(c);
        return row;
    }

    /// <summary>The floating pill at the bottom of a workspace page (檔案總管, 專案) that holds its actions.</summary>
    public static Border RailPill(string name, string label, params Control[] children)
    {
        var items = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6, VerticalAlignment = VerticalAlignment.Center };
        items.Children.AddRange(children);
        var rail = new Border
        {
            Name = name, Child = items, MinHeight = LeafMetrics.RailHeight, Padding = new Thickness(14, 8),
            CornerRadius = new CornerRadius(LeafMetrics.RailRadius), BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Center,
            BoxShadow = new BoxShadows(new BoxShadow { OffsetY = 4, Blur = 16, Color = Color.FromArgb(0x22, 0, 0, 0) }),
        };
        rail[!Border.BackgroundProperty] = Leaf.Res("Bar");
        rail[!Border.BorderBrushProperty] = Leaf.Res("Border");
        AutomationProperties.SetName(rail, label);
        return rail;
    }

    /// <summary>A Leaf yes / no question over the window that holds <paramref name="host"/> (false when there is none).</summary>
    public static async Task<bool> Ask(Control host, string title, string question, Func<string, string> text, UiPrefs? prefs, bool english)
    {
        if (TopLevel.GetTopLevel(host) is not Window owner) return false;
        var dialog = new Window
        {
            Title = title, Width = 440, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
        };
        dialog[!Window.BackgroundProperty] = Leaf.Res("Page");
        var yes = new LeafButton(LeafButtonKind.Primary, text("common.yes"), prefs: prefs, english: english);
        var no = new LeafButton(LeafButtonKind.Secondary, text("common.no"), prefs: prefs, english: english) { IsDefault = true, IsCancel = true };
        yes.Click += (_, _) => dialog.Close(true);
        no.Click += (_, _) => dialog.Close(false);
        var buttons = Row(no, yes);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        dialog.Content = new StackPanel { Margin = new Thickness(20), Spacing = 16, Children = { Label("", question, wrap: true), buttons } };
        return await dialog.ShowDialog<bool>(owner);
    }

    /// <summary>Python's datetime.now(timezone.utc).isoformat(): microseconds only when not zero, then "+00:00".</summary>
    public static string PythonUtcIso(DateTimeOffset time)
    {
        var u = time.ToUniversalTime();
        string iso = u.ToString("yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        long micro = u.Ticks % TimeSpan.TicksPerSecond / 10;
        if (micro != 0) iso += "." + micro.ToString("000000", System.Globalization.CultureInfo.InvariantCulture);
        return iso + "+00:00";
    }

    /// <summary>A small window in the Leaf look (page colour, Leaf font).</summary>
    public static void Dress(Window w, string title, double width)
    {
        w.Title = title;
        w.Width = width;
        w.SizeToContent = SizeToContent.Height;
        w.CanResize = false;
        w.ShowInTaskbar = false;
        w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        w.FontFamily = new FontFamily(UiFonts.For(UiFonts.Current));   // S6.58: the language's own font
        w[!Window.BackgroundProperty] = Leaf.Res("Page");
    }
}
