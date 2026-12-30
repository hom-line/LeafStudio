using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.44 (V8 A): Leaf Chat's line icons, drawn here on a 24×24 grid (not copied from V10's page, whose icons' source is
/// not known). Each is a stroked path in the page's colour.</summary>
public static class ChatIcons
{
    private static readonly Dictionary<string, string> Paths = new(StringComparer.Ordinal)
    {
        ["plus"] = "M12 5 L12 19 M5 12 L19 12",
        ["sprout"] = "M12 21 L12 11 M12 13 C12 8 8 6 4 6 C4 10 7 13 12 13 M12 11 C12 7 15 4 20 4 C20 8 17 11 12 11",
        ["search"] = "M10.5 4 A6.5 6.5 0 1 1 10.49 4 M15.5 15.5 L20 20",
        ["folder"] = "M3 7 L3 18 L21 18 L21 9 L11 9 L9 6 L3 6 Z",
        ["panel"] = "M4 5 L20 5 L20 19 L4 19 Z M9 5 L9 19",
        ["chevron"] = "M7 10 L12 15 L17 10",
        ["chevron-up"] = "M7 14 L12 9 L17 14",
        ["pen"] = "M5 19 L9 18 L19 8 L16 5 L6 15 Z M14 7 L17 10",
        ["right"] = "M10 7 L15 12 L10 17",
        ["left"] = "M14 7 L9 12 L14 17",
        ["mic"] = "M12 4 A3 3 0 0 1 15 7 L15 12 A3 3 0 0 1 9 12 L9 7 A3 3 0 0 1 12 4 M6 11 A6 6 0 0 0 18 11 M12 17 L12 20",
        ["wave"] = "M4 10 L4 14 M8 7 L8 17 M12 4 L12 20 M16 7 L16 17 M20 10 L20 14",   // S6.66
        ["book"] = "M5 4 L5 20 L18 20 L18 4 Z M5 16 L18 16 M9 4 L9 16",
        ["file"] = "M6 3 L14 3 L19 8 L19 21 L6 21 Z M14 3 L14 8 L19 8 M9 13 L16 13 M9 17 L16 17",
        ["link"] = "M10 14 L14 10 M8.5 12.5 L6.5 14.5 A3 3 0 0 0 9.5 17.5 L11.5 15.5 M12.5 8.5 L14.5 6.5 A3 3 0 0 1 17.5 9.5 L15.5 11.5",
        ["think"] = "M12 3 L13.6 9.4 L20 11 L13.6 12.6 L12 19 L10.4 12.6 L4 11 L10.4 9.4 Z M18 17 L18.6 18.4 L20 19 L18.6 19.6 L18 21 L17.4 19.6 L16 19 L17.4 18.4 Z",
        ["send"] = "M12 19 L12 5 M6 11 L12 5 L18 11",
        ["stop"] = "M7 7 L17 7 L17 17 L7 17 Z",
        ["dots"] = "M6 12 L6.01 12 M12 12 L12.01 12 M18 12 L18.01 12",
        ["x"] = "M6 6 L18 18 M18 6 L6 18",
        ["pin"] = "M9 4 L15 4 L14 10 L17 13 L7 13 L10 10 Z M12 13 L12 20",
        ["user"] = "M12 4 A4 4 0 1 1 11.99 4 M4.5 20.5 C5.5 15.5 18.5 15.5 19.5 20.5",          // ACCOUNT_MENU
        ["canvas"] = "M4 5 L20 5 L20 19 L4 19 Z M12 5 L12 19",
        ["compare"] = "M4 6 L10 6 L10 18 L4 18 Z M14 6 L20 6 L20 18 L14 18 Z",
        ["help"] = "M12 3 A9 9 0 1 1 11.99 3 M9.5 9.5 A2.5 2.5 0 1 1 13 11.8 C12.3 12.2 12 12.8 12 13.5 M12 17 L12.01 17",
        ["bolt"] = "M13 3 L5 14 L12 14 L11 21 L19 10 L12 10 Z",
        ["globe"] = "M12 3 A9 9 0 1 1 11.99 3 M3 12 L21 12 M12 3 C9 6 9 18 12 21 C15 18 15 6 12 3",
        ["terminal"] = "M4 5 L20 5 L20 19 L4 19 Z M8 10 L11 12.5 L8 15 M12.5 15 L16 15",
        ["focus"] = "M4 9 L4 4 L9 4 M15 4 L20 4 L20 9 M20 15 L20 20 L15 20 M9 20 L4 20 L4 15 M11 12 L13 12",
        ["theme"] = "M12 3 A9 9 0 1 1 11.99 3 M12 3 L12 21 A9 9 0 0 1 12 3",
        ["models"] = "M12 21 L12 12 M12 12 L6 6 M12 12 L18 6 M6 6 L6.01 6 M18 6 L18.01 6 M12 8 L12.01 8",
        ["mcp"] = "M9 3 L9 8 M15 3 L15 8 M6 8 L18 8 L18 12 A6 6 0 0 1 6 12 Z M12 18 L12 21",
        ["skills"] = "M12 3 L13.8 9.2 L20 11 L13.8 12.8 L12 19 L10.2 12.8 L4 11 L10.2 9.2 Z",
        ["gear"] = "M12 8.5 A3.5 3.5 0 1 1 11.99 8.5 M12 2.5 L12 5 M12 19 L12 21.5 M2.5 12 L5 12 M19 12 L21.5 12 M5.3 5.3 L7.1 7.1 M16.9 16.9 L18.7 18.7 M5.3 18.7 L7.1 16.9 M16.9 7.1 L18.7 5.3",
        ["chip"] = "M7 7 L17 7 L17 17 L7 17 Z M10 3 L10 7 M14 3 L14 7 M10 17 L10 21 M14 17 L14 21 M3 10 L7 10 M3 14 L7 14 M17 10 L21 10 M17 14 L21 14",
        ["copy"] = "M8 8 L19 8 L19 20 L8 20 Z M5 16 L5 4 L16 4",
        ["redo"] = "M20 11 A8 8 0 1 0 17.6 16.7 M20 5 L20 11 L14 11",
        ["speaker"] = "M4 9 L8 9 L13 5 L13 19 L8 15 L4 15 Z M16 9 A4 4 0 0 1 16 15 M18.5 6.5 A8 8 0 0 1 18.5 17.5",
        ["export"] = "M12 3 L12 15 M7 8 L12 3 L17 8 M5 14 L5 20 L19 20 L19 14",
        ["branch"] = "M6 3 L6 15 M18 9 A3 3 0 1 0 17.99 9 M6 15 A3 3 0 1 0 6.01 15 M18 12 C18 15 12 15 6 15",
        ["table"] = "M3 5 L21 5 L21 19 L3 19 Z M3 10 L21 10 M9 5 L9 19",
        ["code"] = "M8 7 L3 12 L8 17 M16 7 L21 12 L16 17 M14 4 L10 20",
        ["idea"] = "M5 5 L10 5 L10 10 L5 10 Z M14 5 L19 5 L19 10 L14 10 Z M9.5 14 L14.5 14 L14.5 19 L9.5 19 Z M7.5 10 L7.5 12 L12 14 M16.5 10 L16.5 12 L12 14",
        ["translate"] = "M6 3 L14 3 L19 8 L19 21 L6 21 Z M9 12 L16 12 M9 16 L14 16",
        ["check"] = "M5 12 L10 17 L19 7",
        ["swap"] = "M7 4 L3 8 L7 12 M3 8 L17 8 M17 12 L21 16 L17 20 M21 16 L7 16",
        ["refresh"] = "M20 11 A8 8 0 0 0 5 7 M4 4 L4 8 L8 8 M4 13 A8 8 0 0 0 19 17 M20 20 L20 16 L16 16",
    };

    public static IReadOnlyCollection<string> Names => Paths.Keys;

    /// <summary>agy S6.44 #9: each shape is read once (the side bar draws one per conversation).</summary>
    private static readonly Dictionary<string, Geometry> Shapes = [];

    private static Geometry ShapeOf(string name)
    {
        if (!Paths.ContainsKey(name)) name = "dots";
        lock (Shapes)
        {
            if (!Shapes.TryGetValue(name, out var g)) Shapes[name] = g = Geometry.Parse(Paths[name]);
            return g;
        }
    }

    /// <summary>A <paramref name="size"/> px icon in the colour <paramref name="token"/>.</summary>
    public static Control Of(string name, double size = 16, string token = "Text")
    {
        var path = new Avalonia.Controls.Shapes.Path
        {
            Data = ShapeOf(name), StrokeThickness = 1.7,
            StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
        };
        path[!Shape.StrokeProperty] = ChatLook.Res(token);
        return new Viewbox
        {
            Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            Child = new Canvas { Width = 24, Height = 24, Children = { path } }, IsHitTestVisible = false,
        };
    }
}
