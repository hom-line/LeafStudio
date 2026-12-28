using System.Text.RegularExpressions;

namespace LeafStem.UI.Controls;

/// <summary>S6.83k (K3 A): one piece of a note's text: plain text, or a code box between ``` lines. The text is kept as
/// it was, so <see cref="CodeFences.Join"/> of <see cref="CodeFences.Split"/> gives the same text back, character for
/// character (notes stay plain text files).</summary>
public sealed record FenceSegment(bool IsCode, string Text, string Open = "", string Body = "", bool NoBody = false, string? Close = null)
{
    /// <summary>The language written after the opening ``` ("" when none).</summary>
    public string Tag => IsCode ? CodeFences.TagOf(Open) : "";

    /// <summary>The segment as it is in the note.</summary>
    public override string ToString() => IsCode ? Open + (NoBody ? "" : "\n" + Body) + (Close is null ? "" : "\n" + Close) : Text;

    public static FenceSegment Plain(string text) => new(false, text);

    /// <summary>A new code box (```tag, an empty line, ```).</summary>
    public static FenceSegment Code(string tag, string body = "") => new(true, "", "```" + tag, body, false, "```");
}

public static partial class CodeFences
{
    /// <summary>Splits <paramref name="text"/> at ``` lines (up to three spaces before; a closing line has at least as
    /// many backticks and nothing else). A box with no closing line runs to the end.</summary>
    public static IReadOnlyList<FenceSegment> Split(string? text)
    {
        text ??= "";
        string[] lines = text.Split('\n');
        var parts = new List<FenceSegment>();
        var plain = new List<string>();
        void FlushPlain()
        {
            if (plain.Count > 0) parts.Add(FenceSegment.Plain(string.Join('\n', plain)));
            plain.Clear();
        }
        for (int i = 0; i < lines.Length; i++)
        {
            var open = OpenLine().Match(lines[i].TrimEnd('\r'));
            if (!open.Success) { plain.Add(lines[i]); continue; }
            FlushPlain();
            int ticks = open.Groups[2].Value.Length;
            int close = -1;
            for (int j = i + 1; j < lines.Length; j++)
            {
                var c = CloseLine().Match(lines[j].TrimEnd('\r'));
                if (c.Success && c.Groups[1].Value.Length >= ticks) { close = j; break; }
            }
            int end = close < 0 ? lines.Length : close;
            var body = lines[(i + 1)..end];
            parts.Add(new FenceSegment(true, "", lines[i], string.Join('\n', body), body.Length == 0, close < 0 ? null : lines[close]));
            i = close < 0 ? lines.Length : close;
        }
        FlushPlain();
        if (parts.Count == 0) parts.Add(FenceSegment.Plain(""));
        return parts;
    }

    /// <summary>The note's text from its segments.</summary>
    public static string Join(IEnumerable<FenceSegment> parts) => string.Join('\n', parts.Select(p => p.ToString()));

    public static bool HasCode(string? text) => Split(text).Any(p => p.IsCode);

    /// <summary>A box with its closing line (a ``` being typed is not a box yet).</summary>
    public static bool HasClosedCode(string? text) => Split(text).Any(p => p.IsCode && p.Close is not null);

    /// <summary>The language word after the backticks of an opening line.</summary>
    public static string TagOf(string open)
    {
        var m = OpenLine().Match(open.TrimEnd('\r'));
        if (!m.Success) return "";
        string info = m.Groups[3].Value.Trim();
        int space = info.IndexOfAny([' ', '\t', '{']);
        return space < 0 ? info : info[..space];
    }

    /// <summary>The opening line with its language changed to <paramref name="tag"/> ("" or null: no language); the
    /// spaces before and the number of backticks stay.</summary>
    public static string WithTag(string open, string? tag)
    {
        var m = OpenLine().Match(open.TrimEnd('\r'));
        return m.Success ? m.Groups[1].Value + m.Groups[2].Value + (tag ?? "") : "```" + (tag ?? "");
    }

    /// <summary>The pieces of one line of plain text: (text, is `inline code`). Single backticks on one line only.</summary>
    public static IEnumerable<(string Text, bool Code)> Inline(string text)
    {
        int at = 0;
        foreach (Match m in InlineCode().Matches(text))
        {
            if (m.Index > at) yield return (text[at..m.Index], false);
            yield return (m.Groups[1].Value, true);
            at = m.Index + m.Length;
        }
        if (at < text.Length) yield return (text[at..], false);
    }

    [GeneratedRegex(@"^( {0,3})(`{3,})([^`]*)$")]
    private static partial Regex OpenLine();

    [GeneratedRegex(@"^ {0,3}(`{3,})\s*$")]
    private static partial Regex CloseLine();

    [GeneratedRegex(@"(?<!`)`([^`\n]+)`(?!`)")]
    private static partial Regex InlineCode();
}

/// <summary>S6.83k (K2 A, K6 A): which colouring a code box gets.</summary>
public static class CodeBoxLanguage
{
    /// <summary>The 20 languages the picker lists (K6 A), in the workbench's order.</summary>
    public static IReadOnlyList<LanguageDefinition> Choices { get; } =
        LanguageGrammarRegistry.AllLanguages.Where(l => l.Language != SyntaxLanguage.Plain).ToArray();

    /// <summary>A language's short name, without the extension ("C# (.cs)" → "C#").</summary>
    public static string NameOf(LanguageDefinition d)
    {
        int cut = d.DisplayName.IndexOf(" (", StringComparison.Ordinal);
        return cut < 0 ? d.DisplayName : d.DisplayName[..cut];
    }

    /// <summary>The language for a box: the written <paramref name="tag"/> first, then (when <paramref name="autoDetect"/>)
    /// the text's features if at least 50% sure; else none. <c>Shown</c> is the name to show ("" when none);
    /// <c>Auto</c> says it was guessed.</summary>
    public static (LanguageDefinition Definition, bool Auto, string Shown) Resolve(string? tag, string body, bool autoDetect)
    {
        if (!string.IsNullOrWhiteSpace(tag))
        {
            string id = CodeGuesser.Detect(body, manual: tag.Trim().ToLowerInvariant()).Language;
            return ById(id) is { } d ? (d, false, NameOf(d)) : (LanguageGrammarRegistry.PlainDefinition, false, tag.Trim());
        }
        if (autoDetect)
        {
            var g = CodeGuesser.Detect(body);
            if (g.Confidence >= 0.5 && ById(g.Language) is { } d) return (d, true, NameOf(d));
        }
        return (LanguageGrammarRegistry.PlainDefinition, autoDetect, "");
    }

    /// <summary>A language by CodeGuesser's id (c is coloured as C / C++).</summary>
    public static LanguageDefinition? ById(string id)
    {
        if (id == "c") id = "cpp";
        return Choices.FirstOrDefault(l => string.Equals(l.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>What to colour in <paramref name="body"/> for <paramref name="d"/>.</summary>
    public static SyntaxSpans Spans(string body, LanguageDefinition d) =>
        d.Language == SyntaxLanguage.Plain || body.Count(c => c == '\n') >= LightweightSyntaxHighlighter.MaxHighlightLines
            ? SyntaxSpans.Empty          // K4 A: past 2,000 lines it stays plain, as in the workbench
            : LightweightSyntaxHighlighter.Spans(body, d.PrimaryExtension);
}
