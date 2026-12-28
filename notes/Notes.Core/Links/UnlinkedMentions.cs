using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Markdown;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.Links;

/// <summary>A note that names another note in its text without linking to it.</summary>
public sealed record UnlinkedMention(NoteIndexEntry Source, string Name, string Context);

/// <summary>LN1: "未連結提及" — notes whose text contains a note's title (or a Markdown alias) outside links and code, and
/// that do not link to it yet. Read only: turning a mention into a link writes the file and comes with the editor (LN2).
/// Latin names must stand as whole words; CJK names match anywhere. Names shorter than 2 characters are not searched.</summary>
public static class UnlinkedMentions
{
    public const int MaxResults = 50;

    public static IReadOnlyList<UnlinkedMention> Find(LinkGraph graph, IEnumerable<NoteIndexEntry> entries, NoteIndexEntry target,
        Func<NoteIndexEntry, string?>? textOf = null, CancellationToken cancel = default)
    {
        textOf ??= MaskedText;
        var names = new[] { target.Title }.Concat(target.Aliases).Select(WikiLinks.NormalizeTitle)
            .Where(n => n.Length >= 2).Distinct(WikiLinks.TitleComparer).OrderByDescending(n => n.Length).ToList();
        if (names.Count == 0) return [];
        var linking = graph.Backlinks(target.DocumentId).Select(b => b.Source.Id).ToHashSet();
        var result = new List<UnlinkedMention>();
        foreach (var e in entries.Where(e => e.IsLinkedNote && e.DocumentId != target.DocumentId && !linking.Contains(e.DocumentId))
                                 .OrderBy(e => e.Title, StringComparer.CurrentCultureIgnoreCase))
        {
            cancel.ThrowIfCancellationRequested();
            string? text;
            try { text = textOf(e); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException) { continue; }
            if (string.IsNullOrEmpty(text)) continue;
            foreach (string name in names)
            {
                int at = IndexOfName(text, name);
                if (at < 0) continue;
                result.Add(new UnlinkedMention(e, name, WikiLinks.Context(text, new WikiLinkMatch(name, null, at, name.Length))));
                break;
            }
            if (result.Count >= MaxResults) break;
        }
        return result;
    }

    /// <summary>The note's text with links, code and frontmatter blanked out (same length, so positions stay).</summary>
    public static string? MaskedText(NoteIndexEntry e)
    {
        if (e.IsMarkdownNote)
        {
            var doc = MdParser.Load(e.Path);
            var chars = doc.Text.ToCharArray();
            Blank(chars, 0, doc.BodyStart);
            foreach (var (s, end) in MdText.CodeRanges(doc.Text, doc.BodyStart)) Blank(chars, s, end);
            foreach (var l in doc.Links) Blank(chars, l.Index, l.Index + l.Length);
            return new string(chars);
        }
        if (e.IsVerifiedNote)
        {
            string text = string.Join("\n", NotesIndexer.TextParts(NoteArchive.Load(e.Path).Document));
            var chars = text.ToCharArray();
            foreach (var m in WikiLinks.Parse(text)) Blank(chars, m.Index, m.Index + m.Length);
            return new string(chars);
        }
        return null;
    }

    private static void Blank(char[] chars, int from, int to)
    {
        for (int i = Math.Max(0, from); i < Math.Min(chars.Length, to); i++) if (chars[i] is not ('\n' or '\r')) chars[i] = ' ';
    }

    internal static int IndexOfName(string text, string name)
    {
        for (int at = text.IndexOf(name, StringComparison.OrdinalIgnoreCase); at >= 0;
             at = at + 1 < text.Length ? text.IndexOf(name, at + 1, StringComparison.OrdinalIgnoreCase) : -1)
        {
            bool startOk = !IsWordChar(name[0]) || at == 0 || !IsWordChar(text[at - 1]);
            int end = at + name.Length;
            bool endOk = !IsWordChar(name[^1]) || end >= text.Length || !IsWordChar(text[end]);
            if (startOk && endOk) return at;
        }
        return -1;
    }

    /// <summary>Latin-style word characters (letters and digits that are not CJK).</summary>
    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) && !(c is (>= '\u2E80' and <= '\u9FFF') or (>= '\uAC00' and <= '\uD7AF') or (>= '\uF900' and <= '\uFAFF'));
}
