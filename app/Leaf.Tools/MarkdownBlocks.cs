using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Leaf.Blocks;

namespace Leaf.Tools;

/// <summary>S6.47 (P3 A): a Leaf Chat answer (Markdown) as note blocks, so <see cref="OfficeExport"/> can write it: headings, paragraphs,
/// lists (nested items indented), quotes, code, tables and dividers. Inline marks become plain text (bold, code and links lose their
/// symbols; a link keeps its address in brackets). Every block passes <see cref="BlockKinds.Validate"/>: too long is cut, odd input
/// (an unclosed fence, a ragged table, control characters) never throws.</summary>
public static partial class MarkdownBlocks
{
    /// <summary>At most this many blocks from one answer or conversation.</summary>
    public const int MaxBlocks = 5000;

    public static BlockDocument Parse(string? markdown)
    {
        var blocks = new List<NoteBlock>();
        var lines = (markdown ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        var paragraph = new List<string>();
        void Add(NoteBlock block)
        {
            if (blocks.Count < MaxBlocks && BlockKinds.Validate(block) is null) blocks.Add(block);
        }
        void Flush()
        {
            if (paragraph.Count == 0) return;
            string text = Cut(string.Join("\n", paragraph.Select(Inline)), BlockKinds.MaxText);
            paragraph.Clear();
            if (text.Trim().Length > 0) Add(NoteBlock.Of("paragraph", new JsonObject { ["text"] = text }));
        }

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            string trimmed = line.TrimStart();
            if (trimmed.Length == 0) { Flush(); continue; }

            if (Fence().Match(trimmed) is { Success: true } fence)
            {
                Flush();
                string mark = fence.Groups[1].Value, info = fence.Groups[2].Value.Trim().ToLowerInvariant();
                var code = new List<string>();
                for (i++; i < lines.Length && !lines[i].TrimStart().StartsWith(mark, StringComparison.Ordinal); i++) code.Add(lines[i]);
                var data = new JsonObject { ["text"] = Cut(Clean(string.Join("\n", code)), BlockKinds.MaxText) };
                string language = info.Split(' ', 2)[0];
                if (language.Length > 0 && LanguageId().IsMatch(language)) data["language"] = language;
                Add(NoteBlock.Of("code", data));
                continue;
            }
            if (Heading().Match(trimmed) is { Success: true } heading)
            {
                Flush();
                string text = Cut(Inline(heading.Groups[2].Value.TrimEnd('#', ' ')), 1000);
                if (text.Trim().Length > 0)
                    Add(NoteBlock.Of("heading", new JsonObject { ["text"] = text, ["level"] = heading.Groups[1].Value.Length }));
                continue;
            }
            if (Divider().IsMatch(trimmed))
            {
                Flush();
                Add(NoteBlock.Of("paragraph", new JsonObject { ["text"] = "────────" }));
                continue;
            }
            if (trimmed.StartsWith('>'))
            {
                Flush();
                var quote = new List<string>();
                for (; i < lines.Length && lines[i].TrimStart().StartsWith('>'); i++) quote.Add(Inline(lines[i].TrimStart()[1..].TrimStart()));
                i--;
                Add(NoteBlock.Of("quote", new JsonObject { ["text"] = Cut(string.Join("\n", quote), BlockKinds.MaxText) }));
                continue;
            }
            if (Item().Match(line) is { Success: true } first)
            {
                Flush();
                bool ordered = char.IsDigit(first.Groups[2].Value[0]);
                int baseIndent = first.Groups[1].Value.Length;
                var items = new JsonArray();
                for (; i < lines.Length; i++)
                {
                    if (Item().Match(lines[i]) is not { Success: true } m)
                    {
                        // a line that goes on the item before it
                        if (lines[i].Trim().Length > 0 && lines[i].StartsWith("  ", StringComparison.Ordinal) && items.Count > 0
                            && !Fence().IsMatch(lines[i].TrimStart()))
                        {
                            string more = items[^1]!.GetValue<string>() + " " + Inline(lines[i].Trim());
                            items[^1] = Cut(more, BlockKinds.MaxCell);
                            continue;
                        }
                        break;
                    }
                    int depth = Math.Clamp((m.Groups[1].Value.Length - baseIndent) / 2, 0, 6);
                    if (depth == 0 && char.IsDigit(m.Groups[2].Value[0]) != ordered) break;
                    if (items.Count < BlockKinds.MaxListItems)
                        items.Add(Cut(new string(' ', depth * 2) + (depth > 0 ? "• " : "") + Inline(m.Groups[3].Value), BlockKinds.MaxCell));
                }
                i--;
                if (items.Count > 0) Add(NoteBlock.Of("list", new JsonObject { ["ordered"] = ordered, ["items"] = items }));
                continue;
            }
            if (trimmed.StartsWith('|') && i + 1 < lines.Length && TableRule().IsMatch(lines[i + 1].Trim()))
            {
                Flush();
                var head = Cells(trimmed);
                var columns = new JsonArray();
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (string cell in head.Take(BlockKinds.MaxTableColumns))
                {
                    string name = Cut(cell.Trim(), 200);
                    if (name.Length == 0 || !names.Add(name))
                    {
                        int n = columns.Count + 1;
                        do name = "欄 " + n++; while (!names.Add(name));
                    }
                    columns.Add(new JsonObject { ["name"] = name });
                }
                var rows = new JsonArray();
                for (i += 2; i < lines.Length && lines[i].TrimStart().StartsWith('|'); i++)
                {
                    if (rows.Count >= BlockKinds.MaxTableRows) continue;
                    var cells = Cells(lines[i].Trim());
                    rows.Add(new JsonArray([.. Enumerable.Range(0, columns.Count).Select(k => (JsonNode)Cut(k < cells.Count ? cells[k] : "", BlockKinds.MaxCell))]));
                }
                i--;
                Add(NoteBlock.Of("table", new JsonObject { ["columns"] = columns, ["rows"] = rows }));
                continue;
            }
            paragraph.Add(line.Trim());
        }
        Flush();
        return new BlockDocument(blocks);
    }

    /// <summary>A table line's cells, without the outer bars; <c>\|</c> stays a bar; inline marks become text.</summary>
    private static List<string> Cells(string line)
    {
        string s = line.Trim();
        if (s.StartsWith('|')) s = s[1..];
        if (s.EndsWith('|') && !s.EndsWith("\\|", StringComparison.Ordinal)) s = s[..^1];
        var cells = new List<string>();
        var cell = new StringBuilder();
        for (int k = 0; k < s.Length; k++)
        {
            if (s[k] == '\\' && k + 1 < s.Length && s[k + 1] == '|') { cell.Append('|'); k++; }
            else if (s[k] == '|') { cells.Add(Inline(cell.ToString().Trim())); cell.Clear(); }
            else cell.Append(s[k]);
        }
        cells.Add(Inline(cell.ToString().Trim()));
        return cells;
    }

    /// <summary>Inline Markdown as plain text: **bold**, *em*, `code`, ~~strike~~ lose their symbols; [text](url) is "text (url)"; ![alt](url) is
    /// "alt"; control characters go.</summary>
    public static string Inline(string text)
    {
        text = Image().Replace(text, m => m.Groups[1].Value);
        text = Link().Replace(text, m => m.Groups[1].Value == m.Groups[2].Value ? m.Groups[1].Value : m.Groups[1].Value + " (" + m.Groups[2].Value + ")");
        text = Code().Replace(text, m => m.Groups[1].Value);
        text = Strong().Replace(text, m => m.Groups[2].Value);
        text = Emphasis().Replace(text, m => m.Groups[1].Value + m.Groups[2].Value);
        text = Strike().Replace(text, m => m.Groups[1].Value);
        return Clean(text);
    }

    private static string Clean(string text)
    {
        var s = new StringBuilder(text.Length);
        for (int k = 0; k < text.Length; k++)
        {
            char c = text[k];
            if (char.IsHighSurrogate(c) && k + 1 < text.Length && char.IsLowSurrogate(text[k + 1])) { s.Append(c).Append(text[++k]); continue; }
            if (char.IsSurrogate(c) || (char.IsControl(c) && c is not ('\n' or '\t'))) continue;
            s.Append(c);
        }
        return s.ToString();
    }

    /// <summary>At most <paramref name="max"/> characters, never half a surrogate pair.</summary>
    private static string Cut(string text, int max)
    {
        if (text.Length <= max) return text;
        int end = max;
        if (end > 0 && char.IsHighSurrogate(text[end - 1])) end--;
        return text[..end];
    }

    [GeneratedRegex(@"^(`{3,}|~{3,})(.*)$")] private static partial Regex Fence();
    [GeneratedRegex(@"^(#{1,6})\s+(.+)$")] private static partial Regex Heading();
    [GeneratedRegex(@"^(\*\s*){3,}$|^(-\s*){3,}$|^(_\s*){3,}$")] private static partial Regex Divider();
    [GeneratedRegex(@"^(\s*)([-*+]|\d{1,9}[.)])\s+(.*)$")] private static partial Regex Item();
    [GeneratedRegex(@"^\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)*\|?$")] private static partial Regex TableRule();
    [GeneratedRegex(@"!\[([^\]]*)\]\([^)]*\)")] private static partial Regex Image();
    [GeneratedRegex(@"\[([^\]]+)\]\(([^)\s]+)\)")] private static partial Regex Link();
    [GeneratedRegex(@"`([^`]+)`")] private static partial Regex Code();
    [GeneratedRegex(@"(\*\*|__)(?=\S)(.+?)(?<=\S)\1")] private static partial Regex Strong();
    [GeneratedRegex(@"~~(?=\S)(.+?)(?<=\S)~~")] private static partial Regex Strike();
    [GeneratedRegex("^[a-z0-9][a-z0-9+#._-]{0,31}$")] private static partial Regex LanguageId();

    [GeneratedRegex(@"(^|[^\w*])\*(?=\S)([^*\n]+?)(?<=\S)\*")] private static partial Regex Emphasis();
}
