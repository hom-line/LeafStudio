using System.Globalization;
using System.Text.Json.Nodes;

namespace DuplexScanPDF.Collection;

/// <summary>export_plan._shape_ops: a shape object as the engine's vector operations on a page of
/// <c>pageWidth</c> x <c>pageHeight</c> points (as displayed). Same operations, same numbers as the Tk version
/// ("path" operations with Points, Closed, Stroke / Fill as [r, g, b, opacity], LineWidth, Dash, Cap, Join).
/// Empty when the object has neither a stroke nor a fill; null when it cannot be drawn (too small).</summary>
public static class ShapeOps
{
    public static JsonArray? For(PageObject shape, double pageWidth, double pageHeight)
    {
        double W = pageWidth, H = pageHeight;
        double cx = shape.X * W;
        double cy = shape.Y * H;
        double w = shape.W * W;
        double h = shape.H * H;

        double width = Math.Max(0.25, shape.StrokeWidth * Math.Min(W, H) / 650.0);
        double[]? dash = null;
        if (shape.StrokeStyle == "dash")
        {
            dash = [Math.Round(Math.Max(2.0, width * 5.0), 2, MidpointRounding.ToEven), Math.Round(Math.Max(2.0, width * 3.0), 2, MidpointRounding.ToEven)];
        }
        else if (shape.StrokeStyle == "dot")
        {
            dash = [Math.Round(Math.Max(1.0, width), 2, MidpointRounding.ToEven), Math.Round(Math.Max(2.0, width * 2.0), 2, MidpointRounding.ToEven)];
        }

        double[]? strokeColor = ParseRgb(shape.Stroke);
        double[]? fillColor = ParseRgb(shape.Fill);
        double opacity = shape.Opacity / 100.0;

        if (strokeColor is null && fillColor is null)
        {
            return [];
        }

        double[] black = [0.0, 0.0, 0.0];

        if (shape.Shape is "line" or "arrow" && shape.Points is not null && shape.Points.Count >= 2)
        {
            var p0 = TransformXy(cx, cy, -w / 2.0 + shape.Points[0].X * w, -h / 2.0 + shape.Points[0].Y * h, shape.Angle);
            var p1 = TransformXy(cx, cy, -w / 2.0 + shape.Points[1].X * w, -h / 2.0 + shape.Points[1].Y * h, shape.Angle);
            double dist = Distance(p0, p1);
            if (dist < 0.5)
            {
                return null;
            }

            var ops = new JsonArray
            {
                MakeLine(p0, p1, strokeColor ?? black, width, dash, opacity)
            };

            if (shape.Shape == "arrow")
            {
                var head = ArrowHeadPoints(p0, p1, Math.Min(dist * 0.48, Math.Max(width * 5.0, 9.0)), Math.Max(width * 4.0, 7.0));
                if (head.Length > 0)
                {
                    var c = strokeColor ?? black;
                    ops.Add(MakePoly(head, closed: true, stroke: c, fill: c, width: Math.Max(0.25, width * 0.7), dash: null, strokeOpacity: opacity, fillOpacity: opacity));
                }
            }

            return ops;
        }

        double pad = Math.Max(2.0, width * 0.8);
        double L = -w / 2.0 + pad;
        double R = w / 2.0 - pad;
        double T = -h / 2.0 + pad;
        double B = h / 2.0 - pad;
        if (R <= L || B <= T)
        {
            return null;
        }

        List<ObjectPoint> pts;
        switch (shape.Shape)
        {
            case "rect":
                pts = [new(L, T), new(R, T), new(R, B), new(L, B)];
                break;
            case "triangle":
                pts = [new(0, T), new(R, B), new(L, B)];
                break;
            case "diamond":
                pts = [new(0, T), new(R, 0), new(0, B), new(L, 0)];
                break;
            case "line":
                pts = LocalPoints(shape, L, T, R, B);
                if (pts.Count < 2) pts = [new(L, B), new(R, T)];
                break;
            case "circle" or "ellipse":
                double rx = (R - L) / 2.0;
                double ry = (B - T) / 2.0;
                if (shape.Shape == "circle") rx = ry = Math.Min(rx, ry);
                pts = new List<ObjectPoint>(96);
                for (int k = 0; k < 96; k++)
                {
                    double angle = k * 2.0 * Math.PI / 96.0;
                    pts.Add(new(rx * Math.Cos(angle), ry * Math.Sin(angle)));
                }
                break;
            case "roundrect":
                double radius = Math.Min((B - T) * 0.25, (R - L) * 0.25);
                pts = new List<ObjectPoint>(64);
                (double cxx, double cyy, double startAngle)[] corners =
                [
                    (R - radius, T + radius, -90.0),
                    (R - radius, B - radius, 0.0),
                    (L + radius, B - radius, 90.0),
                    (L + radius, T + radius, 180.0)
                ];
                foreach (var (cxx, cyy, startAngle) in corners)
                {
                    for (int k = 0; k < 16; k++)
                    {
                        double t = (startAngle + k * 90.0 / 15.0) * Math.PI / 180.0;
                        pts.Add(new(cxx + radius * Math.Cos(t), cyy + radius * Math.Sin(t)));
                    }
                }
                break;
            case "arrow":
                pts = LocalPoints(shape, L, T, R, B);
                if (pts.Count >= 2)
                {
                    var p0 = TransformXy(cx, cy, pts[0].X, pts[0].Y, shape.Angle);
                    var p1 = TransformXy(cx, cy, pts[1].X, pts[1].Y, shape.Angle);
                    var c = strokeColor ?? black;
                    var arrowOps = new JsonArray
                    {
                        MakeLine(p0, p1, c, width, dash, opacity)
                    };
                    var head = ArrowHeadPoints(p0, p1, Math.Max(width * 5.0, Math.Min(w, h) * 0.18), Math.Max(width * 4.0, Math.Min(w, h) * 0.14));
                    if (head.Length > 0)
                    {
                        arrowOps.Add(MakePoly(head, closed: true, stroke: c, fill: strokeColor ?? fillColor ?? black, width: Math.Max(0.25, width * 0.7), dash: null, strokeOpacity: opacity, fillOpacity: opacity));
                    }
                    return arrowOps;
                }
                double ww = width;
                double mid = (L + R) * 0.55;
                pts =
                [
                    new(L, -ww * 1.5),
                    new(mid, -ww * 1.5),
                    new(mid, T),
                    new(R, 0),
                    new(mid, B),
                    new(mid, ww * 1.5),
                    new(L, ww * 1.5)
                ];
                break;
            default:
                return null;
        }

        var points = new ObjectPoint[pts.Count];
        for (int i = 0; i < pts.Count; i++)
        {
            points[i] = TransformXy(cx, cy, pts[i].X, pts[i].Y, shape.Angle);
        }

        if (shape.Shape == "line")
        {
            return [MakeLine(points[0], points[1], strokeColor ?? black, width, dash, opacity)];
        }

        return [MakePoly(points, closed: true, stroke: strokeColor, fill: fillColor, width: width, dash: dash, strokeOpacity: opacity, fillOpacity: opacity)];
    }

    private static double Distance(ObjectPoint a, ObjectPoint b)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static ObjectPoint TransformXy(double cx, double cy, double x, double y, int angle)
    {
        if (angle == 0) return new(cx + x, cy + y);
        double t = angle * Math.PI / 180.0;
        double cs = Math.Cos(t), sn = Math.Sin(t);
        return new(cx + x * cs - y * sn, cy + x * sn + y * cs);
    }

    private static ObjectPoint[] ArrowHeadPoints(ObjectPoint start, ObjectPoint end, double headLength, double headWidth)
    {
        double dx = end.X - start.X;
        double dy = end.Y - start.Y;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist < 0.01) return [];
        double ux = dx / dist, uy = dy / dist;
        double px = -uy, py = ux;
        double baseX = end.X - ux * headLength;
        double baseY = end.Y - uy * headLength;
        return
        [
            end,
            new(baseX + px * headWidth / 2.0, baseY + py * headWidth / 2.0),
            new(baseX - px * headWidth / 2.0, baseY - py * headWidth / 2.0)
        ];
    }

    private static List<ObjectPoint> LocalPoints(PageObject shape, double L, double T, double R, double B)
    {
        var pts = new List<ObjectPoint>();
        if (shape.Points is not null)
        {
            foreach (var p in shape.Points)
            {
                pts.Add(new(L + (R - L) * p.X, T + (B - T) * p.Y));
            }
        }
        return pts;
    }

    internal static double[]? ParseRgb(string? code)
    {
        if (string.IsNullOrEmpty(code)) return null;
        string trimmed = code.TrimStart('#');
        if (trimmed.Length != 6) return null;
        if (byte.TryParse(trimmed.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r) &&
            byte.TryParse(trimmed.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g) &&
            byte.TryParse(trimmed.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
        {
            return [r / 255.0, g / 255.0, b / 255.0];
        }
        return null;
    }

    internal static JsonObject MakeLine(ObjectPoint p0, ObjectPoint p1, double[] color, double width, double[]? dash, double opacity, int cap = 0, int join = 0)
    {
        return new JsonObject
        {
            ["Kind"] = "path",
            ["Points"] = new JsonArray { new JsonArray { p0.X, p0.Y }, new JsonArray { p1.X, p1.Y } },
            ["Stroke"] = new JsonArray { color[0], color[1], color[2], opacity },
            ["LineWidth"] = width,
            ["Dash"] = dash is null ? null : new JsonArray { dash[0], dash[1] },
            ["Cap"] = cap,
            ["Join"] = join
        };
    }

    internal static JsonObject MakePoly(
        ReadOnlySpan<ObjectPoint> points,
        bool closed,
        double[]? stroke,
        double[]? fill,
        double width,
        double[]? dash = null,
        double strokeOpacity = 1.0,
        double fillOpacity = 1.0,
        int cap = 0,
        int join = 0)
    {
        var ptsArray = new JsonArray();
        foreach (var p in points)
        {
            ptsArray.Add(new JsonArray { p.X, p.Y });
        }

        var obj = new JsonObject
        {
            ["Kind"] = "path",
            ["Points"] = ptsArray,
            ["Closed"] = closed,
            ["LineWidth"] = width,
            ["Dash"] = dash is null ? null : new JsonArray { dash[0], dash[1] },
            ["Cap"] = cap,
            ["Join"] = join
        };

        if (stroke is not null)
        {
            obj["Stroke"] = new JsonArray { stroke[0], stroke[1], stroke[2], strokeOpacity };
        }
        if (fill is not null)
        {
            obj["Fill"] = new JsonArray { fill[0], fill[1], fill[2], fillOpacity };
        }

        return obj;
    }
}
