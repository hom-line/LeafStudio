using System.Text.Json;
using System.Text.RegularExpressions;

namespace DuplexScanPDF.Dsp;

/// <summary>The Tk i18n._translate catalogue algorithm for handwriting output.</summary>
public sealed class HandwritingTranslations
{
    private const string CjkRange = @"[\u3000-\u303f\u3400-\u9fff\uf900-\ufaff\uff00-\uffef]";
    private static readonly Regex Cjk = new(CjkRange, RegexOptions.Compiled);
    private static readonly Regex Token = new(@"%%|%(?:\([^)]+\))?[-#0 +]*\d*(?:\.\d+)?[sdifgeExXr]|\{\{|\}\}|\{[^{}]*\}", RegexOptions.Compiled);
    private static readonly Regex Numbered = new(@"\{\d+\}", RegexOptions.Compiled);
    private static readonly Regex NumberedCapture = new(@"\{(\d+)\}", RegexOptions.Compiled);
    private static readonly Regex Prefix = new(@"^([^\w\u3400-\u9fff（「『【《]+)(.+)$", RegexOptions.Singleline | RegexOptions.Compiled);

    private readonly Dictionary<string, string> _exact = new(StringComparer.Ordinal);
    private readonly List<Pattern> _patterns = [];
    private readonly List<string> _heads = [];
    private readonly List<string> _tails = [];

    private sealed record Pattern(int LiteralLength, int PlaceholderCount, int Order,
        string Anchor, Regex Matcher, string English);

    public HandwritingTranslations(string dataPath) : this(File.ReadAllText(dataPath), true) { }

    private static readonly Lazy<HandwritingTranslations> _shared = new(() =>
    {
        using var stream = typeof(HandwritingTranslations).Assembly.GetManifestResourceStream("Leaf.HandwritingTranslations.json")
            ?? throw new InvalidDataException("Missing handwriting translations");
        using var reader = new StreamReader(stream);
        return new HandwritingTranslations(reader.ReadToEnd(), true);
    });

    /// <summary>The catalogue built into Dsp.Core (S5.1e2: the recognizer's English without the Python service).</summary>
    public static HandwritingTranslations Shared => _shared.Value;

    /// <summary>i18n.has_cjk.</summary>
    public static bool HasCjk(string text) => Cjk.IsMatch(text);

    /// <summary>handwriting_ops._en: the English of a Chinese string; other text unchanged.</summary>
    public static string En(string text) => HasCjk(text) ? Shared.Translate(text) : text;

    private HandwritingTranslations(string json, bool _)
    {
        var entries = JsonSerializer.Deserialize<List<string[]>>(json)
            ?? throw new InvalidDataException("Missing handwriting translations");
        foreach (string[] pair in entries)
        {
            if (pair.Length != 2 || string.IsNullOrEmpty(pair[1])) continue;
            string chinese = pair[0], english = pair[1];
            var tokens = Token.Matches(chinese);
            int count = 0, position = 0;
            string anchor = "";
            var expression = new System.Text.StringBuilder("^");
            foreach (Match token in tokens)
            {
                string literal = chinese[position..token.Index];
                if (literal.Length > anchor.Length) anchor = literal;
                expression.Append(Regex.Escape(literal));
                if (token.Value is "%%" or "{{" or "}}")
                {
                    expression.Append(Regex.Escape(token.Value[..1]));
                    if (anchor.Length < 1) anchor = token.Value[..1];
                }
                else
                {
                    expression.Append("(.*?)");
                    count++;
                }
                position = token.Index + token.Length;
            }
            string last = chinese[position..];
            if (last.Length > anchor.Length) anchor = last;
            expression.Append(Regex.Escape(last)).Append('$');
            if (count == 0)
            {
                string normalized = chinese.Replace("%%", "%").Replace("{{", "{").Replace("}}", "}");
                _exact[normalized] = english.Replace("{{", "{").Replace("}}", "}");
                _exact.TryAdd(chinese, english);
            }
            else if (Cjk.IsMatch(anchor))
            {
                int literalLength = Token.Replace(chinese, "").Length;
                _patterns.Add(new Pattern(literalLength, count, _patterns.Count, anchor,
                    new Regex(expression.ToString(), RegexOptions.Singleline), english));
            }
        }
        _patterns.Sort((a, b) =>
        {
            int byLength = b.LiteralLength.CompareTo(a.LiteralLength);
            if (byLength != 0) return byLength;
            int byCount = b.PlaceholderCount.CompareTo(a.PlaceholderCount);
            return byCount != 0 ? byCount : a.Order.CompareTo(b.Order);
        });
        _heads.AddRange(_exact.Keys.Where(key => key.Length >= 2 && (key.EndsWith('：') || key.EndsWith(':')) && Cjk.IsMatch(key))
            .OrderByDescending(key => key.Length));
        _tails.AddRange(_exact.Keys.Where(key => key.Length >= 2 && "；，｜（。、".Contains(key[0]) && Cjk.IsMatch(key))
            .OrderByDescending(key => key.Length));
    }

    public string Translate(string text)
    {
        string? hit = Lookup(text);
        if (hit is not null) return hit;
        Match prefix = Prefix.Match(text);
        if (prefix.Success && Cjk.IsMatch(prefix.Groups[2].Value))
        {
            string remainder = Translate(prefix.Groups[2].Value);
            if (remainder != prefix.Groups[2].Value) return prefix.Groups[1].Value + remainder;
        }
        foreach (string head in _heads)
            if (text.StartsWith(head, StringComparison.Ordinal) && text.Length > head.Length)
                return _exact[head] + Translate(text[head.Length..]);
        foreach (string tail in _tails)
            if (text.EndsWith(tail, StringComparison.Ordinal) && text.Length > tail.Length)
                return Translate(text[..^tail.Length]) + _exact[tail];
        if (text.Contains('\n'))
            return string.Join('\n', text.Split('\n').Select(line => Cjk.IsMatch(line) ? Translate(line) : line));
        foreach ((char separator, string joiner) in new[] { ('｜', " | "), ('；', "; "), ('，', ", ") })
        {
            if (!text.Contains(separator)) continue;
            string[] pieces = text.Split(separator);
            string[] translated = pieces.Select(piece => Cjk.IsMatch(piece) ? Translate(piece.Trim()) : piece.Trim()).ToArray();
            if (translated.Where((value, index) => value != pieces[index].Trim()).Any())
                return string.Join(joiner, translated);
        }
        string stripped = text.Trim();
        if (stripped != text && stripped.Length > 0 && Lookup(stripped) is { } strippedHit)
            return text.Replace(stripped, strippedHit, StringComparison.Ordinal);
        return text;
    }

    private string? Lookup(string text)
    {
        if (_exact.TryGetValue(text, out string? exact)) return exact;
        foreach (Pattern pattern in _patterns)
        {
            if (!text.Contains(pattern.Anchor, StringComparison.Ordinal)) continue;
            Match match = pattern.Matcher.Match(text);
            if (!match.Success) continue;
            string[] groups = match.Groups.Cast<Group>().Skip(1)
                .Select(group => Cjk.IsMatch(group.Value) ? Translate(group.Value) : group.Value).ToArray();
            if (Numbered.IsMatch(pattern.English))
                return NumberedCapture.Replace(pattern.English,
                    item => int.Parse(item.Groups[1].Value) is int index && index < groups.Length ? groups[index] : "")
                    .Replace("{{", "{").Replace("}}", "}");
            int next = 0;
            return Token.Replace(pattern.English, item =>
                item.Value is "%%" or "{{" or "}}" ? item.Value[..1] : next < groups.Length ? groups[next++] : "");
        }
        return null;
    }
}
