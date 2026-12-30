using System.Text;
using System.Text.RegularExpressions;
using DuplexScanPDF.Notes.Links;

namespace DuplexScanPDF.Notes.Markdown;

/// <summary>One line of a text: where it starts and how long it is, without its line break.</summary>
public readonly record struct MdLine(int Start, int Length, string Text);

public sealed record MdHeading(int Level, string Text, int Line);

/// <summary>LN3: a task line of the body (document line from 0), as written.</summary>
public sealed record MdTaskLine(int Line, bool Done, string Text);

/// <summary>A link in a Markdown note: <c>[[筆記]]</c>, <c>[[筆記|顯示]]</c>, <c>[[筆記#標題]]</c>, <c>[[筆記^區塊]]</c>,
/// <c>![[嵌入]]</c> or <c>[[資料夾/筆記]]</c>. <see cref="Index"/> and <see cref="Length"/> cover the whole <c>[[ ]]</c>
/// (with the <c>!</c> of an embed) in the document text.</summary>
public sealed record MdLink(string Target, string? Heading, string? Block, string? Alias, bool Embed, int Index, int Length)
{
    public bool IsPath => Target.Contains('/', StringComparison.Ordinal);
}

/// <summary>A parsed Markdown note (LN1). <see cref="Text"/> is the decoded text with its own line breaks, without the
/// byte order mark (<see cref="HasBom"/> says whether the file had one).</summary>
public sealed class MdDocument
{
    public required string Text { get; init; }
    public bool HasBom { get; init; }
    public string LineEnding { get; init; } = "\n";
    public int BodyStart { get; init; }
    public bool FrontmatterTooLarge { get; init; }
    public MdFrontmatter Frontmatter { get; init; } = MdFrontmatter.Empty;
    public IReadOnlyList<MdHeading> Headings { get; init; } = [];
    public IReadOnlyList<string> Tags { get; init; } = [];
    public IReadOnlyList<string> Aliases { get; init; } = [];
    public IReadOnlyList<string> Blocks { get; init; } = [];
    public IReadOnlyList<MdLink> Links { get; init; } = [];
    public int Words { get; init; }
    public int TasksOpen { get; init; }
    public int TasksDone { get; init; }
    /// <summary>LN3: every task line outside the frontmatter and code, in order.</summary>
    public IReadOnlyList<MdTaskLine> Tasks { get; init; } = [];
    public string Body => Text[BodyStart..];
}

/// <summary>Text helpers shared by the parser and the writer.</summary>
public static class MdText
{
    public static List<MdLine> Lines(string text)
    {
        var lines = new List<MdLine>();
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '\n') continue;
            int end = i > start && text[i - 1] == '\r' ? i - 1 : i;
            lines.Add(new MdLine(start, end - start, text[start..end]));
            start = i + 1;
        }
        if (start <= text.Length) lines.Add(new MdLine(start, text.Length - start, text[start..]));
        return lines;
    }

    /// <summary>The file's line break: CRLF when the first break is CRLF, else LF.</summary>
    public static string LineEnding(string text)
    {
        int n = text.IndexOf('\n', StringComparison.Ordinal);
        return n > 0 && text[n - 1] == '\r' ? "\r\n" : "\n";
    }

    /// <summary>Frontmatter lines: the first line is <c>---</c> and a later line is <c>---</c> or <c>...</c>.
    /// Null when the note has none. <c>BodyStart</c> is the first character after the closing line's break.</summary>
    public static (int OpenLine, int CloseLine, int BodyStart)? SplitFrontmatter(string text)
    {
        if (!text.StartsWith("---", StringComparison.Ordinal)) return null;
        var lines = Lines(text);
        if (lines.Count < 2 || lines[0].Text.TrimEnd() != "---") return null;
        for (int i = 1; i < lines.Count; i++)
        {
            string t = lines[i].Text.TrimEnd();
            if (t is "---" or "...")
            {
                int body = lines[i].Start + lines[i].Length;
                if (body < text.Length && text[body] == '\r') body++;
                if (body < text.Length && text[body] == '\n') body++;
                return (0, i, body);
            }
        }
        return null;
    }

    /// <summary>Ranges [start, end) that are code: fenced blocks (``` or ~~~, an unclosed fence runs to the end) and
    /// inline code spans, from <paramref name="from"/> on.</summary>
    public static List<(int Start, int End)> CodeRanges(string text, int from = 0)
    {
        var ranges = new List<(int, int)>();
        var lines = Lines(text).Where(l => l.Start >= from).ToList();
        int i = 0;
        while (i < lines.Count)
        {
            var fence = Fence(lines[i].Text);
            if (fence is not null)
            {
                int j = i + 1;
                while (j < lines.Count && !(Fence(lines[j].Text) is { } f && f.Char == fence.Value.Char && f.Count >= fence.Value.Count && f.Info.Length == 0)) j++;
                int end = j < lines.Count ? lines[j].Start + lines[j].Length : text.Length;
                ranges.Add((lines[i].Start, end));
                i = j + 1;
                continue;
            }
            InlineCode(text, lines[i], ranges);
            i++;
        }
        return ranges;
    }

    private static (char Char, int Count, string Info)? Fence(string line)
    {
        string t = line.TrimStart(' ');
        if (line.Length - t.Length > 3 || t.Length < 3 || t[0] is not ('`' or '~')) return null;
        int n = 0;
        while (n < t.Length && t[n] == t[0]) n++;
        if (n < 3) return null;
        string info = t[n..].Trim();
        if (t[0] == '`' && info.Contains('`', StringComparison.Ordinal)) return null;
        return (t[0], n, info);
    }

    private static void InlineCode(string text, MdLine line, List<(int, int)> ranges)
    {
        string s = line.Text;
        int i = 0;
        while (i < s.Length)
        {
            if (s[i] != '`') { i++; continue; }
            int n = 0;
            while (i + n < s.Length && s[i + n] == '`') n++;
            int close = -1;
            for (int j = i + n; j < s.Length;)
            {
                if (s[j] != '`') { j++; continue; }
                int m = 0;
                while (j + m < s.Length && s[j + m] == '`') m++;
                if (m == n) { close = j; break; }
                j += m;
            }
            if (close < 0) { i += n; continue; }
            ranges.Add((line.Start + i, line.Start + close + n));
            i = close + n;
        }
    }

    internal static bool Inside(List<(int Start, int End)> ranges, int index) => ranges.Any(r => index >= r.Start && index < r.End);
}

/// <summary>LN1: reads Markdown notes (Leafnote / Obsidian syntax). Only strict UTF-8 is a note (M6 A): other encodings
/// and files over <see cref="MaxBytes"/> stay "preview only" (M8 A). Links inside code are not links.</summary>
public static class MdParser
{
    public const long MaxBytes = 5L * 1024 * 1024;
    public const int MaxLinks = 1000;
    private static readonly Regex LinkPattern = new(@"(!?)\[\[([^\[\]\r\n]{1,100})\]\]", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex HeadingPattern = new(@"^ {0,3}(#{1,6})[ \t]+(.+?)[ \t]*#*[ \t]*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex BlockPattern = new(@"\s\^([A-Za-z0-9-]{1,64})[ \t]*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex TaskPattern = new(@"^\s*(?:[-*+]|\d+[.)])\s+\[([ xX])\]\s", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex TagPattern = new(@"(?<=^|[\s(（，。、；：！？])#([^\s#\[\]()（）,，。、;；:：!！?？'""`<>{}|\\*]+)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    /// <summary>#fff and #ffffff are colours, not tags (as Leafnote).</summary>
    private static readonly Regex HexColour = new("^(?:[0-9A-Fa-f]{3}|[0-9A-Fa-f]{6})$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Decode strict UTF-8 (with or without BOM). False for anything else.</summary>
    public static bool TryDecode(ReadOnlySpan<byte> bytes, out string text, out bool hasBom)
    {
        hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        try
        {
            text = Strict.GetString(hasBom ? bytes[3..] : bytes);
            if (text.Contains('\0', StringComparison.Ordinal)) { text = ""; return false; }
            return true;
        }
        catch (DecoderFallbackException) { text = ""; return false; }
    }

    public static byte[] Encode(string text, bool hasBom)
    {
        byte[] body = Strict.GetBytes(text);
        return hasBom ? [0xEF, 0xBB, 0xBF, .. body] : body;
    }

    /// <summary>Read a note from disk. Throws InvalidDataException MD_TOO_LARGE / MD_NOT_UTF8.</summary>
    public static MdDocument Load(string path) => Load(SafeFiles.ReadBounded(path, MaxBytes));

    public static MdDocument Load(byte[] bytes)
    {
        if (bytes.LongLength > MaxBytes) throw new InvalidDataException("MD_TOO_LARGE");
        if (!TryDecode(bytes, out string text, out bool bom)) throw new InvalidDataException("MD_NOT_UTF8");
        return Parse(text, bom);
    }

    public static MdDocument Parse(string text, bool hasBom = false)
    {
        var split = MdText.SplitFrontmatter(text);
        var lines = MdText.Lines(text);
        var fm = MdFrontmatter.Empty;
        bool tooLarge = false;
        int bodyStart = 0;
        if (split is { } s)
        {
            bodyStart = s.BodyStart;
            int yamlChars = lines[s.CloseLine].Start - (lines[0].Start + lines[0].Length);
            if (yamlChars > MdFrontmatter.MaxChars) tooLarge = true;
            else fm = MdFrontmatter.Parse(lines.Skip(1).Take(s.CloseLine - 1).Select(l => l.Text).ToList(), 1);
        }
        var code = MdText.CodeRanges(text, bodyStart);
        var links = new List<MdLink>();
        foreach (Match m in LinkPattern.Matches(text, bodyStart).Cast<Match>())
        {
            if (links.Count >= MaxLinks) break;
            if (MdText.Inside(code, m.Index)) continue;
            if (ParseLink(m.Groups[2].Value, m.Groups[1].Value.Length > 0, m.Index, m.Length) is { } link) links.Add(link);
        }
        var headings = new List<MdHeading>();
        var blocks = new List<string>();
        var inlineTags = new List<string>();
        int open = 0, done = 0;
        var tasks = new List<MdTaskLine>();
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Start < bodyStart || MdText.Inside(code, line.Start) && !InlineOnly(code, line)) continue;
            if (HeadingPattern.Match(line.Text) is { Success: true } h) headings.Add(new MdHeading(h.Groups[1].Length, h.Groups[2].Value.Trim(), i));
            if (BlockPattern.Match(line.Text) is { Success: true } b) blocks.Add(b.Groups[1].Value);
            if (TaskPattern.Match(line.Text) is { Success: true } t) { bool isDone = t.Groups[1].Value != " "; if (isDone) done++; else open++; tasks.Add(new MdTaskLine(i, isDone, line.Text)); }
            foreach (Match tag in TagPattern.Matches(line.Text).Cast<Match>())
            {
                int at = line.Start + tag.Index;
                if (MdText.Inside(code, at) || links.Any(l => at >= l.Index && at < l.Index + l.Length)) continue;
                string name = tag.Groups[1].Value.TrimEnd('.', '/', '-');
                if (name.Length > 0 && name.Any(c => !char.IsDigit(c)) && !HexColour.IsMatch(name)) inlineTags.Add(name);
            }
        }
        var tags = fm.List("tags", splitSpaces: true).Concat(fm.List("tag", splitSpaces: true)).Select(t => t.TrimStart('#'))
            .Concat(inlineTags).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var aliases = fm.List("aliases").Concat(fm.List("alias")).Select(WikiLinks.NormalizeTitle)
            .Where(WikiLinks.IsLinkableTitle).Distinct(WikiLinks.TitleComparer).ToList();
        return new MdDocument
        {
            Text = text, HasBom = hasBom, LineEnding = MdText.LineEnding(text), BodyStart = bodyStart, FrontmatterTooLarge = tooLarge,
            Frontmatter = fm, Headings = headings, Tags = tags, Aliases = aliases, Blocks = blocks, Links = links,
            Words = CountWords(text, bodyStart), TasksOpen = open, TasksDone = done, Tasks = tasks,
        };
    }

    /// <summary>A line that is only partly inline code still counts (its headings, tasks and tags outside the code).</summary>
    private static bool InlineOnly(List<(int Start, int End)> code, MdLine line) =>
        code.Where(r => line.Start >= r.Start && line.Start < r.End).All(r => r.Start >= line.Start && r.End <= line.Start + line.Length);

    internal static MdLink? ParseLink(string inner, bool embed, int index, int length)
    {
        string[] parts = inner.Split('|', 2);
        string left = parts[0];
        string? alias = parts.Length > 1 ? parts[1].Trim() : null;
        string? heading = null, block = null;
        int cut = left.IndexOfAny(['#', '^']);
        if (cut >= 0)
        {
            string anchor = left[cut..];
            left = left[..cut];
            if (anchor.StartsWith("#^", StringComparison.Ordinal)) block = anchor[2..].Trim();
            else if (anchor.StartsWith('^')) block = anchor[1..].Trim();
            else heading = anchor[1..].Trim();
        }
        string target = WikiLinks.NormalizeTitle(left.Replace('\\', '/'));
        if (target.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) target = target[..^3].TrimEnd();
        target = target.Trim('/');
        if (target.Length == 0) return null;
        return new MdLink(target, string.IsNullOrEmpty(heading) ? null : heading, string.IsNullOrEmpty(block) ? null : block,
            string.IsNullOrEmpty(alias) ? null : alias, embed, index, length);
    }

    /// <summary>Words of the body: every CJK character counts as one, other letters and digits count per run.</summary>
    internal static int CountWords(string text, int from)
    {
        int words = 0;
        bool inWord = false;
        for (int i = from; i < text.Length; i++)
        {
            char c = text[i];
            if (IsCjk(c)) { words++; inWord = false; continue; }
            if (char.IsLetterOrDigit(c)) { if (!inWord) words++; inWord = true; }
            else inWord = false;
        }
        return words;
    }

    private static bool IsCjk(char c) =>
        c is (>= '\u4E00' and <= '\u9FFF') or (>= '\u3400' and <= '\u4DBF') or (>= '\u3040' and <= '\u30FF') or (>= '\uAC00' and <= '\uD7AF') or (>= '\uF900' and <= '\uFAFF');

    /// <summary>First three non-empty body lines, at most <paramref name="maxChars"/> characters (as the .tnote preview).</summary>
    public static string Preview(MdDocument doc, int maxChars)
    {
        var lines = new List<string>();
        int chars = 0;
        foreach (string raw in doc.Body.Split('\n'))
        {
            string line = raw.Replace('\r', ' ').Trim();
            if (line.Length == 0 || line.StartsWith("```", StringComparison.Ordinal) || line.StartsWith("~~~", StringComparison.Ordinal)) continue;
            if (chars + line.Length > maxChars) line = line[..Math.Max(0, maxChars - chars)] + "…";
            lines.Add(line);
            chars += line.Length;
            if (lines.Count == 3 || chars >= maxChars) break;
        }
        return string.Join("\n", lines);
    }

    /// <summary>The line around a link (for backlinks), as <see cref="WikiLinks.Context"/>.</summary>
    public static string Context(MdDocument doc, MdLink link) =>
        WikiLinks.Context(doc.Text, new WikiLinkMatch(link.Target, link.Alias, link.Index, link.Length));
}
