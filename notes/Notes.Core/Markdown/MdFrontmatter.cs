using System.Text;

namespace DuplexScanPDF.Notes.Markdown;

/// <summary>One top-level YAML key of a note's frontmatter. <see cref="Values"/> holds the text values (one for a
/// scalar, several for a list); a nested map or anything this reader does not understand keeps only <see cref="Raw"/>
/// (the original lines) and has no values. Lines are counted in the whole document from 0.</summary>
public sealed record MdField(string Key, string Raw, IReadOnlyList<string> Values, bool IsList, bool IsSimpleScalar, int StartLine, int EndLine);

/// <summary>LN1 M5 A: a small reader and line-exact writer for Markdown frontmatter. It understands the forms
/// notes use (strings, numbers, dates, true/false, <c>- a</c> lists and <c>[a, b]</c> lists, block scalars) and keeps
/// every other key untouched. A write changes only the line of the key it sets; all other bytes stay the same.
/// No YAML package (no NuGet, no download).</summary>
public sealed class MdFrontmatter
{
    public const int MaxChars = 64 * 1024;
    public static readonly MdFrontmatter Empty = new([]);
    public IReadOnlyList<MdField> Fields { get; }

    private MdFrontmatter(IReadOnlyList<MdField> fields) => Fields = fields;

    public MdField? Field(string key) => Fields.FirstOrDefault(f => string.Equals(f.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>The first value of a key, or null.</summary>
    public string? Get(string key) => Field(key) is { Values.Count: > 0 } f ? f.Values[0] : null;

    /// <summary>All values of a key; a scalar written as <c>a, b</c> (or space separated when <paramref name="splitSpaces"/>) is split.</summary>
    public IReadOnlyList<string> List(string key, bool splitSpaces = false)
    {
        if (Field(key) is not { } f) return [];
        if (f.IsList) return f.Values.Where(v => v.Length > 0).ToList();
        if (f.Values.Count == 0) return [];
        char[] seps = splitSpaces ? [',', ' ', '\t'] : [','];
        return f.Values[0].Split(seps, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    /// <summary>Parse the YAML lines (without the <c>---</c> lines). <paramref name="firstLine"/> is the document line
    /// number of <paramref name="lines"/>[0].</summary>
    public static MdFrontmatter Parse(IReadOnlyList<string> lines, int firstLine)
    {
        var fields = new List<MdField>();
        int i = 0;
        while (i < lines.Count)
        {
            string line = lines[i];
            if (line.Trim().Length == 0 || line.TrimStart().StartsWith('#') || IsIndented(line)) { i++; continue; }
            int colon = KeyColon(line);
            if (colon <= 0) { i++; continue; }
            string key = Unquote(line[..colon].Trim());
            string rest = line[(colon + 1)..];
            int start = i;
            int end = i;
            while (end + 1 < lines.Count && (IsIndented(lines[end + 1]) || lines[end + 1].Trim().Length == 0)) end++;
            while (end > start && lines[end].Trim().Length == 0) end--;
            string raw = string.Join("\n", lines.Skip(start).Take(end - start + 1));
            string value = StripComment(rest).Trim();
            var values = new List<string>();
            bool isList = false, simple = false;
            if (value.Length == 0)
            {
                var items = lines.Skip(start + 1).Take(end - start).Where(l => l.Trim().Length > 0).ToList();
                if (items.Count > 0 && items.All(l => l.TrimStart().StartsWith("- ", StringComparison.Ordinal) || l.Trim() == "-"))
                {
                    isList = true;
                    values.AddRange(items.Select(l => Unquote(StripComment(l.TrimStart()[1..]).Trim())));
                }
                else if (items.Count == 0) { simple = true; values.Add(""); }
            }
            else if (value.StartsWith('[') && value.EndsWith(']'))
            {
                isList = true;
                values.AddRange(SplitFlow(value[1..^1]));
            }
            else if (value is "|" or ">" or "|-" or ">-" or "|+" or ">+")
            {
                var block = lines.Skip(start + 1).Take(end - start).Select(l => l.Trim());
                values.Add(string.Join(value.StartsWith('|') ? "\n" : " ", block));
            }
            else if (end == start && !value.StartsWith('{') && !value.StartsWith('&') && !value.StartsWith('*') && !value.StartsWith('!'))
            {
                simple = true;
                values.Add(Unquote(value));
            }
            fields.Add(new MdField(key, raw, values, isList, simple, firstLine + start, firstLine + end));
            i = end + 1;
        }
        return new MdFrontmatter(fields);
    }

    /// <summary>Set one simple key. Returns the new whole document text: only that key's line changes (or one line is
    /// added before the closing <c>---</c>, or a new frontmatter is added at the top). Lists and nested values are refused.</summary>
    public static string SetField(string text, string key, string value)
    {
        if (key.Length == 0 || key.IndexOfAny([':', '\r', '\n', '#']) >= 0 || key.Trim() != key) throw new ArgumentException("Bad key.", nameof(key));
        if (value.IndexOfAny(['\r', '\n']) >= 0) throw new ArgumentException("Value must be one line.", nameof(value));
        string eol = MdText.LineEnding(text);
        string formatted = key + ": " + Quote(value);
        var split = MdText.SplitFrontmatter(text);
        if (split is null) return "---" + eol + formatted + eol + "---" + eol + text;
        var doc = MdParser.Parse(text);
        var lines = MdText.Lines(text);
        if (doc.Frontmatter.Field(key) is { } f)
        {
            if (!f.IsSimpleScalar) throw new NotSupportedException("MD_FIELD_NOT_SIMPLE");
            var line = lines[f.StartLine];
            string original = text.Substring(line.Start, line.Length);
            int colon = KeyColon(original);
            string updated = original[..(colon + 1)] + " " + Quote(value);
            return text[..line.Start] + updated + text[(line.Start + line.Length)..];
        }
        var close = lines[split.Value.CloseLine];
        return text[..close.Start] + formatted + eol + text[close.Start..];
    }

    /// <summary>LN2 (E7 A): set a key to a list, written as one flow line <c>key: [a, b]</c>. A key that is there and is
    /// a list or a simple value is replaced (its lines only); a nested key is refused. A new key goes before the closing
    /// <c>---</c> (or a new frontmatter at the top).</summary>
    public static string SetList(string text, string key, IReadOnlyList<string> values)
    {
        if (key.Length == 0 || key.IndexOfAny([':', '\r', '\n', '#']) >= 0 || key.Trim() != key) throw new ArgumentException("Bad key.", nameof(key));
        if (values.Any(v => v.IndexOfAny(['\r', '\n']) >= 0)) throw new ArgumentException("Values must be one line.", nameof(values));
        string eol = MdText.LineEnding(text);
        string formatted = key + ": [" + string.Join(", ", values.Select(QuoteFlow)) + "]";
        var split = MdText.SplitFrontmatter(text);
        if (split is null) return "---" + eol + formatted + eol + "---" + eol + text;
        var doc = MdParser.Parse(text);
        var lines = MdText.Lines(text);
        if (doc.Frontmatter.Field(key) is { } f)
        {
            if (!f.IsList && !f.IsSimpleScalar) throw new NotSupportedException("MD_FIELD_NOT_SIMPLE");
            var first = lines[f.StartLine];
            var last = lines[f.EndLine];
            string original = text.Substring(first.Start, first.Length);
            int colon = KeyColon(original);
            return text[..first.Start] + original[..(colon + 1)] + " [" + string.Join(", ", values.Select(QuoteFlow)) + "]" + text[(last.Start + last.Length)..];
        }
        var close = lines[split.Value.CloseLine];
        return text[..close.Start] + formatted + eol + text[close.Start..];
    }

    /// <summary>LN2 (E7 A): remove one key and its lines (with the line break after them). Unknown key: the same text.</summary>
    public static string RemoveField(string text, string key)
    {
        if (MdText.SplitFrontmatter(text) is null) return text;
        var doc = MdParser.Parse(text);
        if (doc.Frontmatter.Field(key) is not { } f) return text;
        var lines = MdText.Lines(text);
        int from = lines[f.StartLine].Start;
        int to = f.EndLine + 1 < lines.Count ? lines[f.EndLine + 1].Start : text.Length;
        return text[..from] + text[to..];
    }

    /// <summary>LN2: before and after differ only inside the frontmatter (the body is the same, character for character).</summary>
    public static bool OnlyFrontmatterChanged(string before, string after)
    {
        int b = MdText.SplitFrontmatter(before)?.BodyStart ?? 0;
        int a = MdText.SplitFrontmatter(after)?.BodyStart ?? 0;
        if (MdText.SplitFrontmatter(after) is null) return false;
        return string.Equals(before[b..], after[a..], StringComparison.Ordinal);
    }

    private static string QuoteFlow(string v)
    {
        bool plain = v.Length > 0 && v.Trim() == v && v.IndexOfAny([',', '[', ']', '{', '}', '"', '\'', '#', ':']) < 0 && "-?&*!|>%@`".IndexOf(v[0], StringComparison.Ordinal) < 0;
        return plain ? v : "\"" + v.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }

    private static bool IsIndented(string line) => line.Length > 0 && (line[0] == ' ' || line[0] == '\t');

    /// <summary>Position of the colon ending a key (a colon followed by a space or the line end), outside quotes.</summary>
    private static int KeyColon(string line)
    {
        char quote = '\0';
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
            if (i == 0 && c is '"' or '\'') { quote = c; continue; }
            if (c == '#' && (i == 0 || line[i - 1] == ' ')) return -1;
            if (c == ':' && (i + 1 == line.Length || line[i + 1] is ' ' or '\t')) return i;
        }
        return -1;
    }

    private static string StripComment(string value)
    {
        char quote = '\0';
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
            if (c is '"' or '\'' && value[..i].Trim().Length == 0) { quote = c; continue; }
            if (c == '#' && (i == 0 || value[i - 1] is ' ' or '\t')) return value[..i];
        }
        return value;
    }

    private static IEnumerable<string> SplitFlow(string inner)
    {
        var parts = new List<string>();
        var sb = new StringBuilder();
        char quote = '\0';
        foreach (char c in inner)
        {
            if (quote != '\0') { sb.Append(c); if (c == quote) quote = '\0'; continue; }
            if (c is '"' or '\'') { quote = c; sb.Append(c); continue; }
            if (c == ',') { parts.Add(sb.ToString()); sb.Clear(); continue; }
            sb.Append(c);
        }
        parts.Add(sb.ToString());
        return parts.Select(p => Unquote(p.Trim())).Where(p => p.Length > 0);
    }

    internal static string Unquote(string v)
    {
        if (v.Length >= 2 && v[0] == '"' && v[^1] == '"') return v[1..^1].Replace("\\\"", "\"", StringComparison.Ordinal).Replace("\\\\", "\\", StringComparison.Ordinal);
        if (v.Length >= 2 && v[0] == '\'' && v[^1] == '\'') return v[1..^1].Replace("''", "'", StringComparison.Ordinal);
        return v;
    }

    /// <summary>Quote a value only when plain YAML would read it differently.</summary>
    internal static string Quote(string v)
    {
        bool plain = v.Length > 0 && v.Trim() == v && !v.Contains(": ", StringComparison.Ordinal) && !v.Contains(" #", StringComparison.Ordinal) &&
                     !v.EndsWith(':') && "-?:,[]{}#&*!|>'\"%@`".IndexOf(v[0], StringComparison.Ordinal) < 0;
        return plain ? v : "\"" + v.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }
}
