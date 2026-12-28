using System.Text;
using System.Text.RegularExpressions;

namespace DuplexScanPDF.Notes.Links;

/// <summary>One <c>[[標題]]</c> / <c>[[標題|顯示文字]]</c> found in note text. <paramref name="IdPrefix"/> is the
/// optional short ID of NC-D3 (<c>[[標題|顯示#id=前8碼]]</c>, lower-case hex), used only when two notes share a title.</summary>
public sealed record WikiLinkMatch(string Target, string? Alias, int Index, int Length, string? IdPrefix = null);

/// <summary>Link syntax of the notes centre. Same pattern as test_notes' KnowledgeGraphIndex
/// (1-100 characters, no brackets or line breaks, alias after the first '|'), so a note links the
/// same way in test_notes R5-J/R5-K and here. Links live only in the note text: .tnote is unchanged.</summary>
public static class WikiLinks
{
    public const int MaxTitleLength = 100;
    public const int MaxMatchesPerText = 200;
    /// <summary>NC-D3: the short ID is the first 8 hex digits of the note's document ID.</summary>
    public const int ShortIdLength = 8;
    private static readonly Regex IdSuffix = new(@"#id=([0-9A-Fa-f]{8})\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Pattern = new(@"\[\[([^\[\]\r\n]{1,100})\]\]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static IReadOnlyList<WikiLinkMatch> Parse(string? text)
    {
        var result = new List<WikiLinkMatch>();
        if (string.IsNullOrEmpty(text)) return result;
        foreach (Match m in Pattern.Matches(text).Cast<Match>().Take(MaxMatchesPerText))
        {
            string[] parts = m.Groups[1].Value.Split('|', 2);
            string target = NormalizeTitle(parts[0]);
            if (target.Length == 0) continue;
            string? alias = parts.Length > 1 ? parts[1] : null;
            string? id = null;
            if (alias is not null)
            {
                var suffix = IdSuffix.Match(alias);
                if (suffix.Success)
                {
                    id = suffix.Groups[1].Value.ToLowerInvariant();
                    alias = alias[..suffix.Index];
                }
                alias = alias.Trim();
            }
            result.Add(new WikiLinkMatch(target, string.IsNullOrEmpty(alias) ? null : alias, m.Index, m.Length, id));
        }
        return result;
    }

    /// <summary>Trim + Unicode NFC. Titles compare with <see cref="TitleComparer"/> (ordinal, ignore case).</summary>
    public static string NormalizeTitle(string? title) =>
        (title ?? "").Trim().Normalize(NormalizationForm.FormC);

    public static StringComparer TitleComparer => StringComparer.OrdinalIgnoreCase;

    /// <summary>A title can be the target of a link: not empty, at most 100 characters, and no
    /// bracket, '|' or line break (they would break the <c>[[ ]]</c> syntax).</summary>
    public static bool IsLinkableTitle(string? title)
    {
        string t = NormalizeTitle(title);
        return t.Length is > 0 and <= MaxTitleLength && t.IndexOfAny(['[', ']', '|', '\r', '\n']) < 0;
    }

    /// <summary>NC-D3 short ID of a note: first 8 hex digits of its document ID (lower case).</summary>
    public static string ShortId(Guid id) => id.ToString("N")[..ShortIdLength];

    public static bool MatchesShortId(Guid id, string? prefix) =>
        prefix is { Length: ShortIdLength } && id.ToString("N").StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Link text for a title: <c>[[標題]]</c>, <c>[[標題|顯示]]</c>, or with <paramref name="id"/> the NC-D3 form
    /// <c>[[標題|顯示#id=xxxxxxxx]]</c>. Null when the title cannot be a link target or the link would be longer
    /// than the 100 characters the syntax allows.</summary>
    public static string? Format(string title, string? alias = null, Guid? id = null)
    {
        if (!IsLinkableTitle(title)) return null;
        string t = NormalizeTitle(title);
        string a = new string((alias ?? "").Where(c => c is not ('[' or ']' or '\r' or '\n')).ToArray()).Trim();
        string inner = id is null ? (a.Length == 0 ? t : t + "|" + a) : t + "|" + a + "#id=" + ShortId(id.Value);
        return inner.Length <= MaxTitleLength ? "[[" + inner + "]]" : null;
    }

    /// <summary>The line around a match, cut to at most <paramref name="max"/> characters (for backlink context).</summary>
    public static string Context(string text, WikiLinkMatch match, int max = 80)
    {
        int start = match.Index == 0 ? 0 : text.LastIndexOf('\n', match.Index - 1) + 1;
        int end = text.IndexOf('\n', match.Index + match.Length);
        if (end < 0) end = text.Length;
        string line = text[start..end].Replace('\r', ' ').Trim();
        if (line.Length <= max) return line;
        int centre = Math.Clamp(match.Index - start, 0, line.Length);
        int from = Math.Clamp(centre - max / 2, 0, line.Length - max);
        return (from > 0 ? "…" : "") + line.Substring(from, max - 1).Trim() + "…";
    }

    /// <summary>Pure text rewrite for a rename (N3, NC-D4): <c>[[old]]</c> → <c>[[new]]</c>, keeping any alias.
    /// Returns the new text and how many links changed. Does not touch files.</summary>
    public static (string Text, int Count) RewriteTarget(string text, string oldTitle, string newTitle)
    {
        if (!IsLinkableTitle(newTitle)) throw new ArgumentException("New title cannot be a link target.", nameof(newTitle));
        string oldNorm = NormalizeTitle(oldTitle), newNorm = NormalizeTitle(newTitle);
        int count = 0;
        string rewritten = Pattern.Replace(text, m =>
        {
            if (count >= MaxMatchesPerText) return m.Value;
            string[] parts = m.Groups[1].Value.Split('|', 2);
            if (!TitleComparer.Equals(NormalizeTitle(parts[0]), oldNorm)) return m.Value;
            count++;
            return parts.Length > 1 ? "[[" + newNorm + "|" + parts[1] + "]]" : "[[" + newNorm + "]]";
        });
        return (rewritten, count);
    }
}
