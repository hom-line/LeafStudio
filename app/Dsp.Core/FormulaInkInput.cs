using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DuplexScanPDF.Dsp;

internal sealed record FormulaInkPoint(double X, double Y, double? Pressure);
internal sealed record FormulaInk(double X, double Y, double W, double H, int Angle, string Stroke,
    double StrokeWidth, string StrokeStyle, int Opacity, string Brush, IReadOnlyList<FormulaInkPoint> Points);

/// <summary>The selected ink fields accepted by algo.ink_ops._ink and Annotation.clamped.</summary>
internal static class FormulaInkInput
{
    internal static IReadOnlyList<FormulaInk> Parse(IEnumerable<JsonObject>? strokes)
    {
        if (strokes is null) throw BadArgument();
        var result = new List<FormulaInk>();
        foreach (JsonObject? stroke in strokes)
        {
            if (stroke is null || result.Count == 256) throw BadArgument();
            if (stroke["points"] is not JsonArray source || source.Count is < 1 or > 5000) throw BadArgument();
            var points = new List<FormulaInkPoint>(source.Count);
            foreach (JsonNode? node in source)
            {
                if (node is not JsonArray item || item.Count is < 2 or > 3) throw BadArgument();
                points.Add(new FormulaInkPoint(Finite(item[0]), Finite(item[1]), item.Count == 3 ? Finite(item[2]) : null));
            }

            double x = Field(stroke, "x", .5), y = Field(stroke, "y", .5);
            double w = Field(stroke, "w", .32), h = Field(stroke, "h", .18);
            double width = Field(stroke, "stroke_width", 2);
            int angle = IntegerField(stroke, "angle", 0);
            int opacity = IntegerField(stroke, "opacity", 100);
            string brush = StringField(stroke, "brush", "pen");
            string color = StringField(stroke, "stroke", "#000000");
            string style = StringField(stroke, "stroke_style", "solid");
            result.Add(new FormulaInk(Math.Clamp(x, 0, 1), Math.Clamp(y, 0, 1),
                Math.Clamp(w, .006, 1.5), Math.Clamp(h, .006, 1.5),
                ((angle % 360) + 360) % 360, color, Math.Clamp(width, .2, 24), style,
                Math.Clamp(opacity, 0, 100), brush, points));
        }
        if (result.Count == 0) throw BadArgument();
        return result;
    }

    private static double Field(JsonObject obj, string name, double fallback) =>
        obj.TryGetPropertyValue(name, out JsonNode? value) ? Finite(value) : fallback;

    private static double Finite(JsonNode? node)
    {
        if (node is not JsonValue value || value.GetValueKind() != JsonValueKind.Number)
            throw BadArgument();
        if (!double.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
            || !double.IsFinite(number)) throw BadArgument();
        return number;
    }

    private static int IntegerField(JsonObject obj, string name, int fallback)
    {
        if (!obj.TryGetPropertyValue(name, out JsonNode? node)) return fallback;
        if (node is not JsonValue value) throw BadArgument();
        try
        {
            return value.GetValueKind() switch
            {
                JsonValueKind.Number => checked((int)Finite(node)),
                JsonValueKind.String => int.Parse(value.GetValue<string>(), NumberStyles.Integer,
                    CultureInfo.InvariantCulture),
                JsonValueKind.True => 1,
                JsonValueKind.False => 0,
                _ => throw BadArgument(),
            };
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or InvalidCastException)
        {
            throw BadArgument();
        }
    }

    private static string StringField(JsonObject obj, string name, string fallback)
    {
        if (!obj.TryGetPropertyValue(name, out JsonNode? node)) return fallback;
        if (node is JsonValue value && value.GetValueKind() == JsonValueKind.String)
            return value.GetValue<string>();
        // _ink forwards these optional fields to Annotation without a type check.
        // Non-text values cannot match any drawing brush name; stroke is overwritten black.
        return "";
    }

    private static AlgoException BadArgument() => new("BAD_ARGUMENT");
}
