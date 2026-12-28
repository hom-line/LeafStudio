using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DuplexScanPDF.Dsp;

internal static class TkJson
{
    internal static readonly object SettingsLock = new();
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static JsonNode? Read(string path, bool allowBom = false, int? limit = null)
    {
        using var stream = File.OpenRead(path);
        byte[] bytes;
        if (limit is int max)
        {
            bytes = new byte[max + 1];
            int size = stream.ReadAtLeast(bytes, bytes.Length, false);
            if (size > max) throw new InvalidDataException();
            Array.Resize(ref bytes, size);
        }
        else
        {
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            bytes = buffer.ToArray();
        }
        int offset = allowBom && bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0;
        return JsonNode.Parse(Utf8.GetString(bytes, offset, bytes.Length - offset));
    }

    internal static void Write(string path, string content, bool overwrite, int? limit = null)
    {
        byte[] bytes = Utf8.GetBytes(content);
        if (bytes.Length > limit) throw new InvalidOperationException("Hand-off JSON over 64 KiB.");
        string full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        if (!overwrite && File.Exists(full)) throw new IOException("Target already exists.");
        string temp = full + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        bool created = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, full, overwrite);
        }
        finally { if (created && File.Exists(temp)) File.Delete(temp); }
    }

    // Python's ensure_ascii=False also preserves supplementary Unicode characters.
    internal static string Format(JsonNode? node, int? indent = null)
    {
        var result = new StringBuilder();
        Append(node, 0);
        return result.ToString();

        void Append(JsonNode? value, int depth)
        {
            switch (value)
            {
                case JsonObject obj:
                    WriteContainer('{', '}', obj.Select(pair => (Name: (string?)pair.Key, pair.Value)), depth);
                    break;
                case JsonArray array:
                    WriteContainer('[', ']', array.Select(item => (Name: (string?)null, Value: item)), depth);
                    break;
                case JsonValue scalar when scalar.TryGetValue(out string? str):
                    Quote(str);
                    break;
                default:
                    result.Append(value?.ToJsonString() ?? "null");
                    break;
            }
        }

        void WriteContainer(char open, char close, IEnumerable<(string? Name, JsonNode? Value)> entries, int depth)
        {
            result.Append(open);
            bool first = true;
            foreach (var (name, value) in entries)
            {
                if (!first) result.Append(indent is null ? ", " : ",");
                first = false;
                NewLine(depth + 1);
                if (name is not null) { Quote(name); result.Append(": "); }
                Append(value, depth + 1);
            }
            if (!first) NewLine(depth);
            result.Append(close);
        }

        void NewLine(int depth)
        {
            if (indent is int spaces) result.Append('\n').Append(' ', depth * spaces);
        }

        void Quote(string value)
        {
            result.Append('"');
            foreach (char ch in value)
                result.Append(ch switch
                {
                    '"' => "\\\"",
                    '\\' => "\\\\",
                    '\b' => "\\b",
                    '\f' => "\\f",
                    '\n' => "\\n",
                    '\r' => "\\r",
                    '\t' => "\\t",
                    < ' ' => "\\u" + ((int)ch).ToString("x4"),
                    _ => ch.ToString(),
                });
            result.Append('"');
        }
    }

    internal static string String(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue(out string? text) ? text : "";

    internal static string Truncate(string text, int count) => string.Concat(text.EnumerateRunes().Take(count));

    internal static bool IsReadError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or JsonException or DecoderFallbackException or InvalidDataException;
}
