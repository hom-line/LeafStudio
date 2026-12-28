using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Leaf.Contracts;

namespace Leaf.Blocks;

/// <summary>S6.5 B8 A (V5.5 section 6.2): a block as text for the clipboard. A table copies as TSV by default (so a
/// spreadsheet splits it into cells, NOTE-02); code as its exact source or a Markdown block; a formula as LaTeX; a
/// graph as GraphIR JSON or Mermaid; an SVG as its source (<see cref="NoteStore.ReadSvgSource"/>). Formats not made
/// yet are listed as disabled with the reason. Pure: it only reads the block given.</summary>
public static class BlockCopy
{
    private static readonly CopyFormat[] Later = [CopyFormat.Rtf, CopyFormat.MathMl, CopyFormat.Omml, CopyFormat.Png, CopyFormat.Visio];

    /// <summary>The block kind's formats, the default first; the formats not made yet at the end, disabled, with why.</summary>
    public static IReadOnlyList<CopyCapability> Capabilities(NoteBlock block)
    {
        var list = Enabled(block).Select(f => new CopyCapability(f, true, null)).ToList();
        foreach (var f in Later.Where(f => Applies(block, f)))
            list.Add(new CopyCapability(f, false, f switch
            {
                CopyFormat.Rtf => "rich_text_not_yet: needs the editor (a later stage)",
                CopyFormat.MathMl or CopyFormat.Omml => "formula_conversion_not_yet: needs a LaTeX converter (a later stage)",
                CopyFormat.Png => "rendering_not_yet: needs the block renderer (a later stage)",
                _ => "visio_not_yet: no Visio export in this stage",
            }));
        return list;
    }

    private static IEnumerable<CopyFormat> Enabled(NoteBlock b)
    {
        if (b is null || b.IsUnknown) return [];
        return b.Kind switch
        {
            "table" => [CopyFormat.Tsv, CopyFormat.Csv, CopyFormat.Html, CopyFormat.Markdown],
            "code" => [CopyFormat.PlainText, CopyFormat.FencedMarkdown],
            "formula" => [CopyFormat.Latex],
            "graph" => [CopyFormat.GraphJson, CopyFormat.Mermaid],
            "svg" => [CopyFormat.SvgSource],
            "paragraph" or "heading" or "list" or "quote" => [CopyFormat.PlainText, CopyFormat.Markdown, CopyFormat.Html],
            _ => [],
        };
    }

    private static bool Applies(NoteBlock b, CopyFormat f) => b is not null && !b.IsUnknown && f switch
    {
        CopyFormat.Rtf => b.Kind is "paragraph" or "heading" or "list" or "quote" or "table",
        CopyFormat.MathMl or CopyFormat.Omml => b.Kind == "formula",
        CopyFormat.Png => b.Kind is "graph" or "svg" or "formula",
        CopyFormat.Visio => b.Kind == "graph",
        _ => false,
    };

    /// <summary>The text of <paramref name="block"/> in <paramref name="format"/>, or COPY_FORMAT_UNSUPPORTED (with the
    /// reason for a disabled one). SVG source needs the artifact: use <see cref="NoteStore.ReadSvgSource"/>.</summary>
    public static Result<string> CopyAs(NoteBlock block, CopyFormat format) => CopyAs(block, format, null);

    /// <summary>Copies a block with links to the supplied target file stems in Markdown and HTML.</summary>
    public static Result<string> CopyAs(NoteBlock block, CopyFormat format, Func<Guid, string?>? linkTarget)
    {
        if (block is null || block.IsUnknown || BlockKinds.Validate(block) is not null)
            return Result<string>.Fail(LeafErrors.CopyFormatUnsupported, "block");
        var cap = Capabilities(block).FirstOrDefault(c => c.Format == format);
        if (cap is null) return Result<string>.Fail(LeafErrors.CopyFormatUnsupported, block.Kind + "." + format);
        if (!cap.Enabled) return Result<string>.Fail(LeafErrors.CopyFormatUnsupported, cap.Reason!);
        if (format == CopyFormat.SvgSource) return Result<string>.Fail(LeafErrors.CopyFormatUnsupported, "svg_source_needs_store");
        var d = block.Data;
        string text = block.Kind switch
        {
            "table" => Table(d, format),
            "code" => format == CopyFormat.PlainText ? Str(d, "text") : Fenced(Str(d, "text"), d["language"]?.GetValue<string>()),
            "formula" => Str(d, "latex"),
            "graph" => format == CopyFormat.GraphJson ? d.ToJsonString() : Mermaid(d),
            _ => Text(block, format, linkTarget),
        };
        return Result<string>.Success(text);
    }

    // ------------------------------------------------------------------ tables

    private static string Table(JsonObject d, CopyFormat format)
    {
        var header = d["columns"]!.AsArray().Select(c => c!["name"]!.GetValue<string>()).ToList();
        var rows = d["rows"]!.AsArray().Select(r => r!.AsArray().Select(c => c!.GetValue<string>()).ToList()).ToList();
        var all = new List<List<string>> { header };
        all.AddRange(rows);
        return format switch
        {
            CopyFormat.Tsv => string.Concat(all.Select(r => string.Join("\t", r.Select(TsvCell)) + "\r\n")),
            CopyFormat.Csv => string.Concat(all.Select(r => string.Join(",", r.Select(CsvCell)) + "\r\n")),
            CopyFormat.Html => "<table><thead><tr>" + string.Concat(header.Select(h => "<th>" + Html(h) + "</th>")) + "</tr></thead><tbody>"
                + string.Concat(rows.Select(r => "<tr>" + string.Concat(r.Select(c => "<td>" + Html(c) + "</td>")) + "</tr>")) + "</tbody></table>",
            _ => MarkdownRow(header) + "\n" + "|" + string.Concat(header.Select(_ => " --- |")) + "\n" + string.Concat(rows.Select(r => MarkdownRow(r) + "\n")),
        };
    }

    /// <summary>A TSV cell: quoted (with quotes doubled) when it holds a tab, a line break or a quote, the way a
    /// spreadsheet reads it back as one cell.</summary>
    internal static string TsvCell(string s) =>
        s.IndexOfAny(['\t', '\r', '\n', '"']) >= 0 ? "\"" + s.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : s;

    /// <summary>RFC 4180: quoted when it holds a comma, a line break or a quote.</summary>
    internal static string CsvCell(string s) =>
        s.IndexOfAny([',', '\r', '\n', '"']) >= 0 ? "\"" + s.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : s;

    private static string MarkdownRow(IEnumerable<string> cells) =>
        "|" + string.Concat(cells.Select(c => " " + c.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("|", "\\|", StringComparison.Ordinal)
            .Replace("\r\n", "<br>", StringComparison.Ordinal).Replace("\n", "<br>", StringComparison.Ordinal).Replace("\r", "<br>", StringComparison.Ordinal) + " |"));

    private static string Html(string s) =>
        s.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal)
         .Replace("\"", "&quot;", StringComparison.Ordinal).Replace("'", "&#39;", StringComparison.Ordinal);

    // ------------------------------------------------------------------ code

    /// <summary>A Markdown code block whose fence is longer than any run of backticks in the code, so the code is
    /// never cut short; the code itself is unchanged.</summary>
    internal static string Fenced(string code, string? language)
    {
        int longest = 0, run = 0;
        foreach (char c in code)
        {
            run = c == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }
        string fence = new('`', Math.Max(3, longest + 1));
        return fence + (language ?? "") + "\n" + code + (code.EndsWith('\n') ? "" : "\n") + fence + "\n";
    }

    // ------------------------------------------------------------------ text kinds

    /// <summary>Turns a note title into a file stem for links.</summary>
    public static string LinkFileName(string title)
    {
        var name = new string(title.Select(c => char.IsControl(c) || "\\/:*?\"<>|".Contains(c) ? '_' : c).ToArray());
        int start = 0, end = name.Length;
        while (start < end && (char.IsWhiteSpace(name[start]) || name[start] == '.')) start++;
        end = Math.Min(end, start + 100);
        if (end < name.Length && char.IsHighSurrogate(name[end - 1]) && char.IsLowSurrogate(name[end])) end--;
        while (end > start && (char.IsWhiteSpace(name[end - 1]) || name[end - 1] == '.')) end--;
        return start == end ? "note" : name[start..end];
    }

    private static string Text(NoteBlock b, CopyFormat format, Func<Guid, string?>? linkTarget)
    {
        var d = b.Data;
        bool html = format == CopyFormat.Html;
        var marks = linkTarget is null || format == CopyFormat.PlainText
            ? null : BlockKinds.NoteMarks(b).OrderBy(m => m.Start).ToLookup(m => m.Item);

        string Render(string text, int item = 0)
        {
            if (marks is null || linkTarget is null) return html ? Html(text) : text;

            var output = new StringBuilder();
            int position = 0;
            void AppendText(string part) => output.Append(html ? Html(part) : part);
            foreach (var mark in marks[item])
            {
                if (linkTarget(mark.Note) is not { } target) continue;
                AppendText(text[position..mark.Start]);
                string label = text[mark.Start..mark.End];
                if (html)
                {
                    string href = target.Replace("%", "%25", StringComparison.Ordinal)
                        .Replace(" ", "%20", StringComparison.Ordinal).Replace("#", "%23", StringComparison.Ordinal)
                        .Replace("?", "%3F", StringComparison.Ordinal);
                    output.Append("<a href=\"").Append(Html(href)).Append(".html\">").Append(Html(label)).Append("</a>");
                }
                else
                {
                    label = label.Replace("\\", "\\\\", StringComparison.Ordinal)
                        .Replace("[", "\\[", StringComparison.Ordinal).Replace("]", "\\]", StringComparison.Ordinal);
                    output.Append('[').Append(label).Append("](<").Append(target).Append(".md>)");
                }
                position = mark.End;
            }
            AppendText(text[position..]);
            return output.ToString();
        }
        switch (b.Kind)
        {
            case "heading":
                string h = Render(Str(d, "text"));
                BlockKinds.TryReadInt(d["level"], out int level); // CopyAs already validated the heading.
                return format switch
                {
                    CopyFormat.Markdown => new string('#', level) + " " + h,
                    CopyFormat.Html => $"<h{level}>" + h + $"</h{level}>",
                    _ => h,
                };
            case "list":
                var items = d["items"]!.AsArray().Select((item, i) => Render(item!.GetValue<string>(), i)).ToList();
                bool ordered = d["ordered"]!.GetValue<bool>();
                return format switch
                {
                    CopyFormat.Markdown => string.Join("\n", items.Select((t, i) => (ordered ? (i + 1).ToString(CultureInfo.InvariantCulture) + ". " : "- ") + t)),
                    CopyFormat.Html => (ordered ? "<ol>" : "<ul>") + string.Concat(items.Select(t => "<li>" + t + "</li>")) + (ordered ? "</ol>" : "</ul>"),
                    _ => string.Join("\n", items),
                };
            case "quote":
                string q = Render(Str(d, "text"));
                return format switch
                {
                    CopyFormat.Markdown => string.Join("\n", q.Split('\n').Select(l => "> " + l)),
                    CopyFormat.Html => "<blockquote>" + q + "</blockquote>",
                    _ => q,
                };
            default:
                string p = Render(Str(d, "text"));
                return format == CopyFormat.Html ? "<p>" + p + "</p>" : p;
        }
    }

    // ------------------------------------------------------------------ graphs

    /// <summary>Mermaid text of a graph: nodes renamed n0, n1... (so an ID never needs escaping); a label's quote and
    /// bar are written as Mermaid entities, line breaks as spaces.</summary>
    internal static string Mermaid(JsonObject d)
    {
        var sb = new StringBuilder(d["layout"]!.GetValue<string>() == "mindmap" ? "flowchart TD\n" : "flowchart LR\n");
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var n in d["nodes"]!.AsArray())
        {
            string id = n!["id"]!.GetValue<string>(), name = "n" + names.Count.ToString(CultureInfo.InvariantCulture);
            names[id] = name;
            string label = Label(n["label"]!.GetValue<string>());
            string shape = n["shape"]?.GetValue<string>() ?? "box";
            sb.Append("  ").Append(name).Append(shape switch
            {
                "round" => "(\"" + label + "\")",
                "diamond" => "{\"" + label + "\"}",
                "circle" => "((\"" + label + "\"))",
                _ => "[\"" + label + "\"]",
            }).Append('\n');
        }
        foreach (var e in d["edges"]!.AsArray())
        {
            sb.Append("  ").Append(names[e!["from"]!.GetValue<string>()]).Append(" -->");
            if (e["label"]?.GetValue<string>() is { Length: > 0 } l) sb.Append('|').Append(Label(l)).Append('|');
            sb.Append(' ').Append(names[e["to"]!.GetValue<string>()]).Append('\n');
        }
        return sb.ToString();
    }

    private static string Label(string s) =>
        s.Replace("#", "#35;", StringComparison.Ordinal).Replace("\"", "#quot;", StringComparison.Ordinal).Replace("|", "#124;", StringComparison.Ordinal)
         .Replace("\r\n", " ", StringComparison.Ordinal).Replace('\n', ' ').Replace('\r', ' ');

    private static string Str(JsonObject d, string name) => d[name]?.GetValue<string>() ?? "";
}
