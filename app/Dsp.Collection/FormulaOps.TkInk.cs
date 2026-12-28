using System.Text.Json.Nodes;

namespace DuplexScanPDF.Collection;

public static partial class FormulaOps
{
    /// <summary>S4.14b: an ink object as the Tk Annotation fields the service's formula-propose reads
    /// (algo/ink_ops.py INK_FIELDS): box, angle, colour, width, style, opacity, brush and the points local to the box
    /// ([x, y] or [x, y, pressure]).</summary>
    public static JsonObject TkInk(PageObject o)
    {
        var pts = new JsonArray();
        foreach (var p in o.Points ?? [])
            pts.Add(p.Pressure is { } pr ? new JsonArray(p.X, p.Y, pr) : new JsonArray(p.X, p.Y));
        return new JsonObject
        {
            ["x"] = o.X, ["y"] = o.Y, ["w"] = o.W, ["h"] = o.H, ["angle"] = o.Angle, ["stroke"] = o.Stroke,
            ["stroke_width"] = o.StrokeWidth, ["stroke_style"] = o.StrokeStyle, ["opacity"] = o.Opacity, ["brush"] = o.Brush,
            ["points"] = pts,
        };
    }
}
