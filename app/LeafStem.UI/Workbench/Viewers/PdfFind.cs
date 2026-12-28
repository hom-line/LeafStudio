using System.Globalization;
using System.Text;

namespace LeafStem.UI.Workbench;

/// <summary>S6.81 (P2 A): one place a text was found: its page (0-based), which one on that page (0-based), and the words around it.</summary>
public sealed record PdfHit(int Page, int Nth, string Around);

/// <summary>S6.81 (P2 A): finding a text in a PDF's pages. Spaces and line breaks do not count (a PDF's text breaks lines where the page
/// does); letters are compared without case. The n-th one on a page is framed from the page's runs of text.</summary>
public static class PdfFind
{
    public const int MostHits = 1000, Around = 24;

    /// <summary>The text without spaces, and where each of its characters was in the text.</summary>
    public static (string Text, int[] At) Squeeze(string text)
    {
        var sb = new StringBuilder(text.Length);
        var at = new List<int>(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsWhiteSpace(text[i]) || char.IsControl(text[i])) continue;
            sb.Append(char.ToLower(text[i], CultureInfo.InvariantCulture));
            at.Add(i);
        }
        return (sb.ToString(), at.ToArray());
    }

    /// <summary>Every place on one page, at most <paramref name="room"/>.</summary>
    public static List<PdfHit> InPage(int page, string text, string query, int room)
    {
        var hits = new List<PdfHit>();
        string q = Squeeze(query).Text;
        if (q.Length == 0 || room <= 0) return hits;
        var (squeezed, at) = Squeeze(text);
        for (int i = squeezed.IndexOf(q, StringComparison.Ordinal), n = 0; i >= 0 && hits.Count < room; i = squeezed.IndexOf(q, i + 1, StringComparison.Ordinal), n++)
        {
            int from = at[i], to = at[i + q.Length - 1] + 1;
            int start = Math.Max(0, from - Around), end = Math.Min(text.Length, to + Around);
            string around = (start > 0 ? "…" : "") + text[start..end].ReplaceLineEndings(" ") + (end < text.Length ? "…" : "");
            hits.Add(new PdfHit(page, n, around.Trim()));
        }
        return hits;
    }

    /// <summary>The boxes of the n-th place on a page, from its runs (a part of a run by its share of characters); none when the
    /// runs do not have it.</summary>
    public static List<(double X, double Y, double W, double H)> Boxes(IReadOnlyList<PdfRun> runs, string query, int nth)
    {
        var boxes = new List<(double, double, double, double)>();
        string q = Squeeze(query).Text;
        if (q.Length == 0) return boxes;
        var sb = new StringBuilder();
        var owner = new List<(int Run, int Index, int Count)>();
        for (int r = 0; r < runs.Count; r++)
        {
            var (squeezed, _) = Squeeze(runs[r].Text);
            for (int k = 0; k < squeezed.Length; k++) owner.Add((r, k, squeezed.Length));
            sb.Append(squeezed);
        }
        string all = sb.ToString();
        int found = -1;
        for (int i = all.IndexOf(q, StringComparison.Ordinal), n = 0; i >= 0; i = all.IndexOf(q, i + 1, StringComparison.Ordinal), n++)
            if (n == nth) { found = i; break; }
        if (found < 0) return boxes;
        foreach (var part in owner.Skip(found).Take(q.Length).GroupBy(o => o.Run))
        {
            var run = runs[part.Key];
            int count = part.First().Count, first = part.Min(o => o.Index), last = part.Max(o => o.Index);
            double share = run.Width / Math.Max(1, count);
            boxes.Add((run.X + first * share, run.Y, (last - first + 1) * share, run.Height));
        }
        return boxes;
    }
}
