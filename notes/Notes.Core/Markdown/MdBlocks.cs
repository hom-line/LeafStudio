using System.Text;
using System.Text.RegularExpressions;

namespace DuplexScanPDF.Notes.Markdown;

public enum MdBlockKind { Heading, Paragraph, ListItem, Quote, Callout, Code, Math, Table, Rule, Embed }

/// <summary>One block of the reading view. <see cref="Line"/> is the 0-based document line it starts on (a task box
/// is ticked by its line). <see cref="Rows"/> holds a table's cells; <see cref="Children"/> a quote's or callout's blocks.</summary>
public sealed record MdBlock(MdBlockKind Kind, int Line, string Text)
{
    public int Level { get; init; }
    public bool Ordered { get; init; }
    public string Marker { get; init; } = "";
    public bool? Task { get; init; }
    public string Language { get; init; } = "";
    public string CalloutKind { get; init; } = "";
    public IReadOnlyList<IReadOnlyList<string>> Rows { get; init; } = [];
    public IReadOnlyList<MdBlock> Children { get; init; } = [];
}

public enum MdSpanKind { Text, Bold, Italic, BoldItalic, Strike, Highlight, Code, WikiLink, Link, Image, Tag, Break }

/// <summary>One piece of a line: text with its style, a [[link]] (<see cref="Target"/>, <see cref="Heading"/>, shown as
/// <see cref="Text"/>), a [text](address) (<see cref="Target"/> is the address), a picture, a #tag.</summary>
public sealed record MdSpan(MdSpanKind Kind, string Text, string Target = "", string? Heading = null, bool Embed = false);

/// <summary>LN2 (E4 A): the reading view's own small Markdown reader (blocks, then each line's pieces). Nothing is
/// fetched or run: it only splits text. Same rules as the index for code (fenced, inline) and links.</summary>
public static partial class MdBlocks
{
    public static readonly IReadOnlySet<string> CalloutKinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "note", "tip", "info", "warning", "danger", "success", "question", "quote" };

    [GeneratedRegex(@"^(#{1,6})\s+(.*?)\s*#*\s*$")] private static partial Regex HeadingLine();
    [GeneratedRegex(@"^(\s*)([-*+]|\d{1,9}[.)])\s+(.*)$")] private static partial Regex ListLine();
    [GeneratedRegex(@"^\[([ xX])\]\s+(.*)$")] private static partial Regex TaskText();
    [GeneratedRegex(@"^\s{0,3}([-*_])(\s*\1){2,}\s*$")] private static partial Regex RuleLine();
    [GeneratedRegex(@"^\s*(```+|~~~+)\s*([^\s`]*)")] private static partial Regex FenceLine();
    [GeneratedRegex(@"^\[!(\w+)\][+-]?\s*(.*)$")] private static partial Regex CalloutHead();
    [GeneratedRegex(@"^!\[\[([^\[\]\n]+)\]\]\s*$")] private static partial Regex EmbedLine();
    [GeneratedRegex(@"^\s*\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)*\|?\s*$")] private static partial Regex TableRule();

    /// <summary>The blocks of a note's body. <paramref name="text"/> is the whole note; the frontmatter is skipped.</summary>
    public static IReadOnlyList<MdBlock> Parse(string text, int maxChars = int.MaxValue)
    {
        var lines = MdText.Lines(text);
        int first = 0;
        if (MdText.SplitFrontmatter(text) is { } fm) first = fm.CloseLine + 1;
        var list = new List<MdBlock>();
        int used = 0;
        Read(lines.Select(l => l.Text).ToList(), first, lines.Count, list, ref used, maxChars);
        return list;
    }

    private static void Read(IReadOnlyList<string> lines, int from, int to, List<MdBlock> list, ref int used, int maxChars, int lineOffset = 0)
    {
        int i = from;
        while (i < to && used < maxChars)
        {
            string line = lines[i];
            used += line.Length + 1;
            if (line.Trim().Length == 0) { i++; continue; }
            if (FenceLine().Match(line) is { Success: true } fence)
            {
                string mark = fence.Groups[1].Value;
                int end = i + 1;
                while (end < to && !lines[end].TrimStart().StartsWith(mark, StringComparison.Ordinal)) end++;
                string body = string.Join("\n", lines.Skip(i + 1).Take(end - i - 1));
                used += body.Length;
                list.Add(new MdBlock(MdBlockKind.Code, i + lineOffset, body) { Language = fence.Groups[2].Value });
                i = Math.Min(to, end + 1);
                continue;
            }
            if (line.Trim() == "$$")
            {
                int end = i + 1;
                while (end < to && lines[end].Trim() != "$$") end++;
                list.Add(new MdBlock(MdBlockKind.Math, i + lineOffset, string.Join("\n", lines.Skip(i + 1).Take(end - i - 1))));
                i = Math.Min(to, end + 1);
                continue;
            }
            if (HeadingLine().Match(line) is { Success: true } h)
            {
                list.Add(new MdBlock(MdBlockKind.Heading, i + lineOffset, h.Groups[2].Value) { Level = h.Groups[1].Length });
                i++;
                continue;
            }
            if (RuleLine().IsMatch(line)) { list.Add(new MdBlock(MdBlockKind.Rule, i + lineOffset, "")); i++; continue; }
            if (EmbedLine().Match(line.Trim()) is { Success: true } embed)
            {
                list.Add(new MdBlock(MdBlockKind.Embed, i + lineOffset, embed.Groups[1].Value));
                i++;
                continue;
            }
            if (line.TrimStart().StartsWith('>'))
            {
                int end = i;
                var inner = new List<string>();
                while (end < to && lines[end].TrimStart().StartsWith('>'))
                {
                    string t = lines[end].TrimStart()[1..];
                    inner.Add(t.StartsWith(' ') ? t[1..] : t);
                    end++;
                }
                var children = new List<MdBlock>();
                string kind = "", title = "";
                int start = 0;
                if (inner.Count > 0 && CalloutHead().Match(inner[0].Trim()) is { Success: true } c && CalloutKinds.Contains(c.Groups[1].Value))
                {
                    kind = c.Groups[1].Value.ToLowerInvariant();
                    title = c.Groups[2].Value;
                    start = 1;
                }
                int innerUsed = 0;
                Read(inner, start, inner.Count, children, ref innerUsed, int.MaxValue, i + lineOffset);
                list.Add(kind.Length > 0
                    ? new MdBlock(MdBlockKind.Callout, i + lineOffset, title) { CalloutKind = kind, Children = children }
                    : new MdBlock(MdBlockKind.Quote, i + lineOffset, "") { Children = children });
                i = end;
                continue;
            }
            if (ListLine().Match(line) is { Success: true } li)
            {
                string body = li.Groups[3].Value;
                bool? task = null;
                if (TaskText().Match(body) is { Success: true } t) { task = t.Groups[1].Value != " "; body = t.Groups[2].Value; }
                else if (body is "[ ]" or "[x]" or "[X]") { task = body != "[ ]"; body = ""; }
                string marker = li.Groups[2].Value;
                list.Add(new MdBlock(MdBlockKind.ListItem, i + lineOffset, body)
                {
                    Level = Indent(li.Groups[1].Value), Ordered = char.IsDigit(marker[0]), Marker = marker, Task = task,
                });
                i++;
                continue;
            }
            if (line.Contains('|') && i + 1 < to && TableRule().IsMatch(lines[i + 1]))
            {
                var rows = new List<IReadOnlyList<string>> { Cells(line) };
                int end = i + 2;
                while (end < to && lines[end].Contains('|') && lines[end].Trim().Length > 0) { rows.Add(Cells(lines[end])); end++; }
                list.Add(new MdBlock(MdBlockKind.Table, i + lineOffset, "") { Rows = rows });
                i = end;
                continue;
            }
            // a paragraph: lines up to a blank line or another kind of block
            var sb = new StringBuilder(line.Trim());
            int next = i + 1;
            while (next < to && lines[next].Trim().Length > 0 && !StartsBlock(lines, next, to))
            {
                sb.Append('\n').Append(lines[next].Trim());
                used += lines[next].Length + 1;
                next++;
            }
            list.Add(new MdBlock(MdBlockKind.Paragraph, i + lineOffset, sb.ToString()));
            i = next;
        }
    }

    private static bool StartsBlock(IReadOnlyList<string> lines, int i, int to)
    {
        string l = lines[i];
        return FenceLine().IsMatch(l) || HeadingLine().IsMatch(l) || RuleLine().IsMatch(l) || l.TrimStart().StartsWith('>') ||
               ListLine().IsMatch(l) || l.Trim() == "$$" || EmbedLine().IsMatch(l.Trim()) ||
               (l.Contains('|') && i + 1 < to && TableRule().IsMatch(lines[i + 1]));
    }

    private static int Indent(string spaces) => spaces.Sum(c => c == '\t' ? 4 : 1) / 2;

    private static List<string> Cells(string line)
    {
        string t = line.Trim();
        if (t.StartsWith('|')) t = t[1..];
        if (t.EndsWith('|') && !t.EndsWith("\\|", StringComparison.Ordinal)) t = t[..^1];
        return t.Split('|').Select(c => c.Trim()).ToList();
    }

    // ------------------------------------------------------------ the pieces of one line
    [GeneratedRegex(@"(?<code>`[^`\n]+`)|(?<wiki>!?\[\[[^\[\]\n]+\]\])|(?<img>!\[[^\]\n]*\]\([^)\s]+(?:\s+""[^""]*"")?\))|(?<link>\[[^\]\n]+\]\([^)\s]+(?:\s+""[^""]*"")?\))|(?<bi>\*\*\*[^*\n]+\*\*\*)|(?<b>\*\*[^*\n]+\*\*|__[^_\n]+__)|(?<i>\*[^*\s][^*\n]*\*|(?<![\w])_[^_\s][^_\n]*_(?![\w]))|(?<s>~~[^~\n]+~~)|(?<h>==[^=\n]+==)|(?<tag>(?<![\w&#/])#[\p{L}\p{N}_/-]*[\p{L}_/-][\p{L}\p{N}_/-]*)|(?<br>\n)")]
    private static partial Regex InlineToken();

    public static IReadOnlyList<MdSpan> Inline(string text)
    {
        var spans = new List<MdSpan>();
        int at = 0;
        foreach (Match m in InlineToken().Matches(text))
        {
            if (m.Index > at) spans.Add(new MdSpan(MdSpanKind.Text, text[at..m.Index]));
            string v = m.Value;
            if (m.Groups["code"].Success) spans.Add(new MdSpan(MdSpanKind.Code, v[1..^1]));
            else if (m.Groups["wiki"].Success)
            {
                bool embed = v.StartsWith('!');
                string inner = v[(embed ? 3 : 2)..^2];
                var link = MdParser.ParseLink(inner, embed, 0, v.Length);
                if (link is null) spans.Add(new MdSpan(MdSpanKind.Text, v));
                else
                {
                    string shown = link.Alias ?? (link.Heading is { } hd ? link.Target + " › " + hd : link.Block is { } bl ? link.Target + " ^" + bl : link.Target);
                    spans.Add(new MdSpan(embed && IsPicture(link.Target) ? MdSpanKind.Image : MdSpanKind.WikiLink, shown, link.Target, link.Heading, embed)
                        { });
                }
            }
            else if (m.Groups["img"].Success)
            {
                int close = v.IndexOf("](", StringComparison.Ordinal);
                spans.Add(new MdSpan(MdSpanKind.Image, v[2..close], Address(v[(close + 2)..^1])));
            }
            else if (m.Groups["link"].Success)
            {
                int close = v.IndexOf("](", StringComparison.Ordinal);
                spans.Add(new MdSpan(MdSpanKind.Link, v[1..close], Address(v[(close + 2)..^1])));
            }
            else if (m.Groups["bi"].Success) spans.Add(new MdSpan(MdSpanKind.BoldItalic, v[3..^3]));
            else if (m.Groups["b"].Success) spans.Add(new MdSpan(MdSpanKind.Bold, v[2..^2]));
            else if (m.Groups["i"].Success) spans.Add(new MdSpan(MdSpanKind.Italic, v[1..^1]));
            else if (m.Groups["s"].Success) spans.Add(new MdSpan(MdSpanKind.Strike, v[2..^2]));
            else if (m.Groups["h"].Success) spans.Add(new MdSpan(MdSpanKind.Highlight, v[2..^2]));
            else if (m.Groups["tag"].Success) spans.Add(new MdSpan(MdSpanKind.Tag, v, v[1..]));
            else spans.Add(new MdSpan(MdSpanKind.Break, "\n"));
            at = m.Index + m.Length;
        }
        if (at < text.Length) spans.Add(new MdSpan(MdSpanKind.Text, text[at..]));
        return spans;
    }

    /// <summary>A picture's name: <c>![[name|400]]</c> keeps its width separately (<see cref="Width"/>).</summary>
    public static bool IsPicture(string target) => MdAttachments.Extensions.Contains(System.IO.Path.GetExtension(target.Trim()));

    /// <summary>The width asked for in <c>![[picture|400]]</c> (the alias is a number), else null.</summary>
    public static double? Width(MdSpan span) =>
        span.Kind == MdSpanKind.Image && int.TryParse(span.Text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int w) && w is > 0 and <= 4000 ? w : null;

    private static string Address(string inner)
    {
        string a = inner.Trim();
        int quote = a.IndexOf(" \"", StringComparison.Ordinal);
        return quote > 0 ? a[..quote] : a;
    }
}
