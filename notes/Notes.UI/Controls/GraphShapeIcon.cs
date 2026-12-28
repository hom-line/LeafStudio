using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace DuplexScanPDF.Notes.UI.Controls;

/// <summary>S6.83j J3: a group's shape in its colour (the legend and the card), as the graph draws it.</summary>
public sealed class GraphShapeIcon : Control
{
    public static readonly StyledProperty<int> ShapeProperty = AvaloniaProperty.Register<GraphShapeIcon, int>(nameof(Shape), -1);
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<GraphShapeIcon, IBrush?>(nameof(Fill));

    static GraphShapeIcon() => AffectsRender<GraphShapeIcon>(ShapeProperty, FillProperty);

    public GraphShapeIcon() { Width = 16; Height = 16; }

    public int Shape { get => GetValue(ShapeProperty); set => SetValue(ShapeProperty, value); }
    public IBrush? Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }

    public override void Render(DrawingContext dc)
    {
        var geo = new StreamGeometry();
        using (var g = geo.Open())
            GraphSurface.AddShape(g, Shape, new Point(Bounds.Width / 2, Bounds.Height / 2), Math.Min(Bounds.Width, Bounds.Height) / 2 / 1.45);
        dc.DrawGeometry(Fill ?? Brushes.Gray, null, geo);
    }
}
