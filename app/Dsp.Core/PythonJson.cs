using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace DuplexScanPDF.Dsp;

/// <summary>Python json.dumps' spacing, order and float spelling for GlyphSense's on-disk formats.</summary>
internal static class PythonJson
{
    internal static string Dumps(object? value, int? indent = null, bool sortKeys = false, bool compact = false)
    {
        var output = new StringBuilder();
        Write(output, value, 0, indent, sortKeys, compact);
        return output.ToString();
    }

    internal static object? FromElement(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => FromObject(value),
        JsonValueKind.Array => value.EnumerateArray().Select(FromElement).ToList(),
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => Number(value),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    };

    private static object Number(JsonElement value)
    {
        string raw = value.GetRawText();
        if (!raw.Contains('.') && !raw.Contains('e') && !raw.Contains('E'))
            return BigInteger.Parse(raw, CultureInfo.InvariantCulture);
        return value.GetDouble();
    }

    private static Dictionary<string, object?> FromObject(JsonElement value)
    {
        var output = new Dictionary<string, object?>();
        foreach (var property in value.EnumerateObject()) output[property.Name] = FromElement(property.Value);
        return output;
    }

    private static void Write(StringBuilder output, object? value, int depth, int? indent, bool sortKeys, bool compact)
    {
        switch (value)
        {
            case null: output.Append("null"); return;
            case bool flag: output.Append(flag ? "true" : "false"); return;
            case string text: WriteString(output, text); return;
            case double number: output.Append(Float(number)); return;
            case float number: output.Append(Float(number)); return;
            case int number: output.Append(number.ToString(CultureInfo.InvariantCulture)); return;
            case long number: output.Append(number.ToString(CultureInfo.InvariantCulture)); return;
            case BigInteger number: output.Append(number.ToString(CultureInfo.InvariantCulture)); return;
            case IDictionary<string, object?> map:
            {
                output.Append('{');
                IEnumerable<KeyValuePair<string, object?>> items = sortKeys
                    ? map.OrderBy(p => p.Key, StringComparer.Ordinal) : map;
                bool first = true;
                foreach (var (key, item) in items)
                {
                    if (!first) output.Append(',');
                    if (indent is not null) { output.Append('\n'); output.Append(' ', (depth + 1) * indent.Value); }
                    else if (!compact && !first) output.Append(' ');
                    WriteString(output, key);
                    output.Append(compact ? ":" : ": ");
                    Write(output, item, depth + 1, indent, sortKeys, compact);
                    first = false;
                }
                if (!first && indent is not null) { output.Append('\n'); output.Append(' ', depth * indent.Value); }
                output.Append('}');
                return;
            }
            case IEnumerable list:
            {
                output.Append('[');
                bool first = true;
                foreach (object? item in list)
                {
                    if (!first) output.Append(',');
                    if (indent is not null) { output.Append('\n'); output.Append(' ', (depth + 1) * indent.Value); }
                    else if (!compact && !first) output.Append(' ');
                    Write(output, item, depth + 1, indent, sortKeys, compact);
                    first = false;
                }
                if (!first && indent is not null) { output.Append('\n'); output.Append(' ', depth * indent.Value); }
                output.Append(']');
                return;
            }
            default: throw new ArgumentException("Unsupported JSON value: " + value.GetType().Name);
        }
    }

    private static string Float(double number)
    {
        string result = number.ToString("R", CultureInfo.InvariantCulture).Replace('E', 'e');
        if (!result.Contains('.') && !result.Contains('e')) result += ".0";
        return result;
    }

    private static void WriteString(StringBuilder output, string text)
    {
        output.Append('"');
        foreach (char ch in text)
        {
            switch (ch)
            {
                case '"': output.Append("\\\""); break;
                case '\\': output.Append("\\\\"); break;
                case '\b': output.Append("\\b"); break;
                case '\f': output.Append("\\f"); break;
                case '\n': output.Append("\\n"); break;
                case '\r': output.Append("\\r"); break;
                case '\t': output.Append("\\t"); break;
                default:
                    if (ch < 32) output.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                    else output.Append(ch);
                    break;
            }
        }
        output.Append('"');
    }
}
