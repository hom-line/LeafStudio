using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.44 (V2 A): Leaf WebUI V10's look on the home page: its green "surface" colours in light and dark (from the page's own
/// CSS variables), round raised panels, pills and the composer. Brushes are named "Lc" + token, put on the home page only, so the
/// rest of Leaf Studio keeps its own colours. Light or dark follows Leaf Studio's theme.</summary>
public static class ChatLook
{
    public static readonly IReadOnlyList<string> Tokens =
    [
        "Page", "Side", "Raised", "Inset", "Hover", "Text", "Muted", "Line", "LineStrong", "Accent", "AccentSoft", "AccentText",
        "Amber", "Red", "UserFrom", "UserTo", "UserText", "Code", "CodeText", "Dim", "Tip", "TipText", "OnAccent", "AccentStrong",
    ];

    public static readonly IReadOnlyDictionary<string, Color> Light = Table(
        "#F6F8F7", "#F2F6F4", "#FFFFFF", "#FFFFFF", "#E9F0EC", "#0F1714", "#5B6B64", "#140F1714", "#240F1714", "#059669", "#1F10B981", "#065F46",
        "#F59E0B", "#B91C1C", "#0F1714", "#1E2D26", "#F6F8F7", "#121715", "#EEF3F0", "#660F1714", "#0F1714", "#F6F8F7", "#FFFFFF", "#047857");

    public static readonly IReadOnlyDictionary<string, Color> Dark = Table(
        "#0A0E0C", "#121815", "#121815", "#141B18", "#1E2823", "#F1F5F3", "#93A39B", "#14FFFFFF", "#29FFFFFF", "#34D399", "#2434D399", "#6EE7B7",
        "#F59E0B", "#EF4444", "#1E3A2F", "#24483A", "#F1F5F3", "#0B0F0D", "#EEF3F0", "#99000000", "#F1F5F3", "#0A0E0C", "#05261A", "#34D399");

    private static Dictionary<string, Color> Table(params string[] hex)
    {
        if (hex.Length != Tokens.Count) throw new ArgumentException("token count");
        var t = new Dictionary<string, Color>();
        for (int i = 0; i < hex.Length; i++) t[Tokens[i]] = Color.Parse(hex[i]);
        return t;
    }

    public static string Key(string token) => "Lc" + token;

    public static IReadOnlyDictionary<string, Color> For(ThemeVariant? theme) => theme == ThemeVariant.Dark ? Dark : Light;

    /// <summary>Puts both themes' brushes into a control's resources.</summary>
    public static void ApplyTo(Control control)
    {
        foreach (var (theme, table) in new[] { (ThemeVariant.Light, Light), (ThemeVariant.Dark, Dark) })
        {
            var d = new ResourceDictionary();
            foreach (var (token, color) in table) d[Key(token)] = new SolidColorBrush(color);
            control.Resources.ThemeDictionaries[theme] = d;
        }
    }

    public static DynamicResourceExtension Res(string token) => new(Key(token));

    public static readonly BoxShadows Surface = BoxShadows.Parse("0 2 10 0 #0A0F2319");
    public static readonly BoxShadows Soft = BoxShadows.Parse("0 10 30 0 #140F2319");

    /// <summary>A text in the page's colours.</summary>
    public static TextBlock Text(string text, double size, string token = "Text", FontWeight weight = FontWeight.Normal, bool wrap = false)
    {
        var t = new TextBlock
        {
            Text = text, FontWeight = weight, VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            [!TextBlock.FontSizeProperty] = LeafType.Of(size),
        };
        t[!TextBlock.ForegroundProperty] = Res(token);
        return t;
    }

    /// <summary>A raised round panel (V10's sidebar, right rail, composer, cards).</summary>
    public static Border Panel(Control child, double radius, string back = "Side", bool soft = false)
    {
        var b = new Border { Child = child, CornerRadius = new CornerRadius(radius), BorderThickness = new Thickness(1), BoxShadow = soft ? Soft : Surface };
        b[!Border.BackgroundProperty] = Res(back);
        b[!Border.BorderBrushProperty] = Res(soft ? "LineStrong" : "Line");
        return b;
    }

    /// <summary>A button with V10's look: <paramref name="kind"/> "rail" (40×40 raised icon), "icon" (32×32 flat icon), "pill"
    /// (rounded, icon and words), "row" (full width, left aligned), "primary" (green), "chip" (small).</summary>
    public static Button Button(string name, string tip, Control content, string kind, Action action)
    {
        var b = new Button
        {
            Name = name, Content = content, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
            HorizontalContentAlignment = kind == "row" ? HorizontalAlignment.Left : HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(1),
        };
        switch (kind)
        {
            case "rail":
                (b.Width, b.Height, b.Padding, b.CornerRadius) = (40, 40, new Thickness(0), new CornerRadius(13));
                b[!Avalonia.Controls.Primitives.TemplatedControl.BackgroundProperty] = Res("Raised");
                b[!Avalonia.Controls.Primitives.TemplatedControl.BorderBrushProperty] = Res("Line");
                break;
            case "icon":
                (b.Width, b.Height, b.Padding, b.CornerRadius) = (34, 34, new Thickness(0), new CornerRadius(17));
                b.Background = Brushes.Transparent;
                b.BorderBrush = Brushes.Transparent;
                break;
            case "primary":
                (b.Padding, b.CornerRadius) = (new Thickness(16, 7), new CornerRadius(12));
                // agy S6.44 #7: a darker green under white words (5.5:1)
                b[!Avalonia.Controls.Primitives.TemplatedControl.BackgroundProperty] = Res("AccentStrong");
                b[!Avalonia.Controls.Primitives.TemplatedControl.ForegroundProperty] = Res("OnAccent");
                b.BorderBrush = Brushes.Transparent;
                break;
            case "row":
                (b.Padding, b.CornerRadius, b.HorizontalAlignment) = (new Thickness(10, 7), new CornerRadius(10), HorizontalAlignment.Stretch);
                b.Background = Brushes.Transparent;
                b.BorderBrush = Brushes.Transparent;
                break;
            case "chip":
                (b.Padding, b.CornerRadius) = (new Thickness(10, 4), new CornerRadius(999));
                b[!Avalonia.Controls.Primitives.TemplatedControl.BackgroundProperty] = Res("Raised");
                b[!Avalonia.Controls.Primitives.TemplatedControl.BorderBrushProperty] = Res("Line");
                break;
            default: // pill
                (b.Padding, b.CornerRadius) = (new Thickness(12, 6), new CornerRadius(999));
                b[!Avalonia.Controls.Primitives.TemplatedControl.BackgroundProperty] = Res("Raised");
                b[!Avalonia.Controls.Primitives.TemplatedControl.BorderBrushProperty] = Res("Line");
                break;
        }
        if (kind != "primary") b[!Avalonia.Controls.Primitives.TemplatedControl.ForegroundProperty] = Res("Text");
        AutomationProperties.SetName(b, tip);
        ToolTip.SetTip(b, tip);
        b.Click += (_, _) => action();
        return b;
    }

    /// <summary>An icon followed by words.</summary>
    public static StackPanel IconText(string icon, string text, double size = LeafMetrics.Body, string token = "Text", FontWeight weight = FontWeight.Normal) =>
        new() { Orientation = Orientation.Horizontal, Spacing = 8, Children = { ChatIcons.Of(icon, 16, token), Text(text, size, token, weight) } };

    /// <summary>A small status dot (V10's ● in the pills).</summary>
    public static Ellipse Dot(string token)
    {
        var e = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
        e[!Shape.FillProperty] = Res(token);
        return e;
    }

    /// <summary>A small tag (V10's 平衡, 本機, 主模型 A).</summary>
    public static Border Tag(string text, string back = "AccentSoft", string fore = "AccentText")
    {
        var b = new Border { Child = Text(text, LeafMetrics.Small - 1, fore, FontWeight.SemiBold), Padding = new Thickness(7, 1), CornerRadius = new CornerRadius(999), VerticalAlignment = VerticalAlignment.Center };
        b[!Border.BackgroundProperty] = Res(back);
        return b;
    }

    /// <summary>A thin line across.</summary>
    public static Border Rule()
    {
        var b = new Border { Height = 1, Margin = new Thickness(0, 4) };
        b[!Border.BackgroundProperty] = Res("Line");
        return b;
    }
}
