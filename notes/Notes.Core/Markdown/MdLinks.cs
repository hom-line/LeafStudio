using System.Text;
using DuplexScanPDF.Notes.Links;

namespace DuplexScanPDF.Notes.Markdown;

/// <summary>LN1: pure text edits of links in a Markdown note. Nothing here touches files.</summary>
public static class MdLinks
{
    /// <summary>Rename: <c>[[old]]</c> → <c>[[new]]</c> in the body (not in code or frontmatter). Only the name part of
    /// each link changes: <c>!</c>, <c>#標題</c>, <c>^區塊</c> and <c>|顯示</c> stay exactly as written. Path links
    /// (<c>[[資料夾/筆記]]</c>) are left alone. Returns the new text and how many links changed.</summary>
    public static (string Text, int Count) RewriteTarget(string text, string oldTitle, string newTitle)
    {
        if (!WikiLinks.IsLinkableTitle(newTitle)) throw new ArgumentException("New title cannot be a link target.", nameof(newTitle));
        string oldNorm = WikiLinks.NormalizeTitle(oldTitle), newNorm = WikiLinks.NormalizeTitle(newTitle);
        var doc = MdParser.Parse(text);
        var sb = new StringBuilder(text);
        int count = 0;
        foreach (var link in doc.Links.Where(l => !l.IsPath && WikiLinks.TitleComparer.Equals(l.Target, oldNorm)).OrderByDescending(l => l.Index))
        {
            int innerStart = link.Index + (link.Embed ? 3 : 2);
            int innerEnd = link.Index + link.Length - 2;
            string inner = text[innerStart..innerEnd];
            int cut = inner.IndexOfAny(['#', '^', '|']);
            string rest = cut < 0 ? "" : inner[cut..];
            string replaced = newNorm + rest;
            if (replaced.Length > WikiLinks.MaxTitleLength) continue;
            sb.Remove(innerStart, innerEnd - innerStart).Insert(innerStart, replaced);
            count++;
        }
        return (sb.ToString(), count);
    }

    /// <summary>The check of a rename write: the two texts are the same outside their links, they have the same
    /// links in the same order, and every link that differs went from <paramref name="oldTitle"/> to
    /// <paramref name="newTitle"/> with the rest of the link unchanged.</summary>
    public static bool OnlyRenamed(string before, string after, string oldTitle, string newTitle)
    {
        var a = MdParser.Parse(before);
        var b = MdParser.Parse(after);
        if (a.Links.Count != b.Links.Count) return false;
        if (!string.Equals(WithoutLinks(a), WithoutLinks(b), StringComparison.Ordinal)) return false;
        for (int i = 0; i < a.Links.Count; i++)
        {
            var x = a.Links[i];
            var y = b.Links[i];
            if (x.Embed != y.Embed || x.Heading != y.Heading || x.Block != y.Block || x.Alias != y.Alias) return false;
            if (string.Equals(x.Target, y.Target, StringComparison.Ordinal)) continue;
            if (!WikiLinks.TitleComparer.Equals(x.Target, WikiLinks.NormalizeTitle(oldTitle)) ||
                !string.Equals(y.Target, WikiLinks.NormalizeTitle(newTitle), StringComparison.Ordinal)) return false;
        }
        return true;
    }

    private static string WithoutLinks(MdDocument doc)
    {
        var sb = new StringBuilder();
        int at = 0;
        foreach (var l in doc.Links)
        {
            sb.Append(doc.Text, at, l.Index - at).Append('\u0001');
            at = l.Index + l.Length;
        }
        return sb.Append(doc.Text, at, doc.Text.Length - at).ToString();
    }
}
