// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Text.RegularExpressions;

namespace LeafStem.Orchestrator.Search;

public sealed record FindReplaceOptions(
    bool CaseSensitive = false,
    bool WholeWord = false,
    bool UseRegex = false);

public sealed record MatchSpan(
    int StartIndex,
    int Length,
    int LineNumber,
    int Column);

public sealed record DocumentFindResult(
    IReadOnlyList<MatchSpan> Matches,
    string? ErrorMessage = null,
    bool TimedOut = false);

public sealed record DocumentReplaceResult(
    string NewContent,
    int ReplacedCount,
    string? ErrorMessage = null);

/// <summary>
/// Pure C# single-document Find &amp; Replace engine supporting CaseSensitive (Aa), WholeWord (ab), and UseRegex (.*).
/// </summary>
public static class DocumentFindReplaceEngine
{
    /// <summary>S6.61: all of it together takes no longer than this (a rule that finds nothing at every place, for example).</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    public static DocumentFindResult FindAll(string? content, string? pattern, FindReplaceOptions? options = null, int most = int.MaxValue, CancellationToken cancel = default)
    {
        options ??= new FindReplaceOptions();
        if (string.IsNullOrEmpty(content) || string.IsNullOrEmpty(pattern))
        {
            return new DocumentFindResult(Array.Empty<MatchSpan>());
        }

        if (!TryBuildRegex(pattern, options, out var regex, out string? error))
        {
            return new DocumentFindResult(Array.Empty<MatchSpan>(), error);
        }

        var lineStarts = BuildLineStartOffsets(content);
        var spans = new List<MatchSpan>();

        try
        {
            // one after the other: a list of all would also keep the empty ones
            long begun = Environment.TickCount64;
            int looked = 0;
            for (var m = regex!.Match(content); m.Success; m = m.NextMatch())
            {
                if ((++looked & 1023) == 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (Environment.TickCount64 - begun > Patience.TotalMilliseconds) return new DocumentFindResult(spans, "正規表達式匹配逾時，請簡化樣式。", TimedOut: true);
                }
                if (m.Length == 0) continue;
                if (spans.Count >= most) break;
                var (line, col) = ComputeLineAndColumn(lineStarts, m.Index);
                spans.Add(new MatchSpan(m.Index, m.Length, line, col));
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return new DocumentFindResult(spans, "正規表達式匹配逾時，請簡化樣式。", TimedOut: true);
        }

        return new DocumentFindResult(spans);
    }

    public static DocumentReplaceResult ReplaceSingle(
        string content,
        MatchSpan target,
        string replacement,
        FindReplaceOptions? options = null)
    {
        options ??= new FindReplaceOptions();
        if (content is null || target.StartIndex < 0 || target.Length <= 0 || target.StartIndex + target.Length > content.Length)
        {
            return new DocumentReplaceResult(content ?? string.Empty, 0);
        }

        string safeReplacement = replacement ?? string.Empty;
        string replaced = content[..target.StartIndex] + safeReplacement + content[(target.StartIndex + target.Length)..];
        return new DocumentReplaceResult(replaced, 1);
    }

    /// <summary>S6.62: what one match becomes ($1 and the like with a rule); null: the match is not at this place (any more).</summary>
    public static string? ReplacementFor(string content, MatchSpan target, string pattern, string replacement, FindReplaceOptions options)
    {
        if (TooMuch(content, replacement, options) || !TryBuildRegex(pattern, options, out var regex, out _)) return null;
        try
        {
            var m = regex!.Match(content, target.StartIndex);
            return !m.Success || m.Index != target.StartIndex || m.Length != target.Length ? null : options.UseRegex ? m.Result(replacement) : replacement;
        }
        catch (RegexMatchTimeoutException) { return null; }
    }

    /// <summary>S6.62: more letters than this are not put in at once.</summary>
    private const long MostMade = 20_000_000;

    /// <summary>Each $ can become the whole text: so many that one place alone could need gigabytes.</summary>
    private static bool TooMuch(string content, string? replacement, FindReplaceOptions options) =>
        options.UseRegex && (long)content.Length * (replacement ?? "").Count(c => c == '$') > 10 * MostMade;

    public static DocumentReplaceResult ReplaceAll(
        string content,
        string pattern,
        string replacement,
        FindReplaceOptions? options = null)
    {
        options ??= new FindReplaceOptions();
        if (string.IsNullOrEmpty(content) || string.IsNullOrEmpty(pattern))
        {
            return new DocumentReplaceResult(content ?? string.Empty, 0);
        }

        if (!TryBuildRegex(pattern, options, out var regex, out string? error))
        {
            return new DocumentReplaceResult(content, 0, error);
        }

        if (TooMuch(content, replacement, options)) return new DocumentReplaceResult(content, 0, "取代的內容太大。");
        string safeReplacement = replacement ?? string.Empty;
        int count = 0;
        long made = 0;          // with $_ each place can become the whole text
        long begun = Environment.TickCount64;

        try
        {
            string updated = regex!.Replace(content, m =>
            {
                if (m.Length == 0) return m.Value;
                if ((++count & 1023) == 0 && Environment.TickCount64 - begun > Patience.TotalMilliseconds) throw new RegexMatchTimeoutException();
                string put = options.UseRegex ? m.Result(safeReplacement) : safeReplacement;
                return (made += put.Length) <= MostMade ? put : throw new RegexMatchTimeoutException();
            });

            return new DocumentReplaceResult(updated, count);
        }
        catch (RegexMatchTimeoutException)
        {
            return new DocumentReplaceResult(content, 0, "正規表達式取代逾時，請簡化樣式。");
        }
    }

    public static bool TryBuildRegex(string pattern, FindReplaceOptions options, out Regex? regex, out string? error)
    {
        regex = null;
        error = null;

        try
        {
            string expr = options.UseRegex ? pattern : Regex.Escape(pattern);
            if (options.WholeWord)
            {
                expr = $@"\b(?:{expr})\b";
            }

            var regexOpts = RegexOptions.Compiled | RegexOptions.Multiline;
            if (!options.CaseSensitive)
            {
                regexOpts |= RegexOptions.IgnoreCase;
            }

            regex = new Regex(expr, regexOpts, TimeSpan.FromSeconds(2));
            return true;
        }
        catch (ArgumentException ex)
        {
            error = $"正規表達式語法錯誤：{ex.Message}";
            return false;
        }
    }

    private static List<int> BuildLineStartOffsets(string content)
    {
        var starts = new List<int> { 0 };
        for (int i = 0; i < content.Length; i++)
        {
            if (content[i] == '\n')
            {
                starts.Add(i + 1);
            }
        }

        return starts;
    }

    private static (int Line, int Column) ComputeLineAndColumn(List<int> lineStarts, int index)
    {
        int pos = lineStarts.BinarySearch(index);
        int lineIdx = pos >= 0 ? pos : (~pos - 1);
        lineIdx = Math.Clamp(lineIdx, 0, lineStarts.Count - 1);
        return (lineIdx + 1, (index - lineStarts[lineIdx]) + 1);
    }
}
