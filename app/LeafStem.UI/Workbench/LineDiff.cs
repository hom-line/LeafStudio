using System.Globalization;
using System.Text;

namespace LeafStem.UI.Workbench;

/// <summary>S6.62: what is different between two texts, line by line. DiffEngineService needs memory for all lines times all lines; this one
/// also works for long files: with very many differences the whole part in the middle is shown as another one.</summary>
internal sealed class LineDiff
{
    public const int MostEdits = 2000, MostRows = 20_000, Around = 3;

    /// <summary>' ' the same, '-' only before, '+' only after, '…' lines left out.</summary>
    public IReadOnlyList<char> Kinds { get; }
    public string Text { get; }
    public int Added { get; }
    public int Removed { get; }
    public bool Cut { get; }

    private LineDiff(List<char> kinds, string text, int added, int removed, bool cut) => (Kinds, Text, Added, Removed, Cut) = (kinds, text, added, removed, cut);

    public static LineDiff Make(string before, string after)
    {
        var (a, b) = (Split(before), Split(after));
        var steps = Steps(a, b);
        // line ends are drawn when without them a line that went and one that came would look the same
        var gone = steps.Where(s => s.Kind == '-').Select(s => a[s.Before].TrimEnd('\r', '\n')).ToHashSet(StringComparer.Ordinal);
        bool ends = steps.Any(s => s.Kind == '+' && gone.Contains(b[s.After].TrimEnd('\r', '\n')));
        var kinds = new List<char>();
        var text = new StringBuilder();
        int added = steps.Count(s => s.Kind == '+'), removed = steps.Count(s => s.Kind == '-'), last = -1;
        bool cut = false;
        var near = new bool[steps.Count];
        for (int i = 0, from = -1; i < steps.Count; i++)
        {
            if (steps[i].Kind != ' ') from = i;
            if (from >= 0 && i - from <= Around) near[i] = true;
        }
        for (int i = steps.Count - 1, from = -1; i >= 0; i--)
        {
            if (steps[i].Kind != ' ') from = i;
            if (from >= 0 && from - i <= Around) near[i] = true;
        }
        for (int i = 0; i < steps.Count; i++)
        {
            if (!near[i]) continue;
            if (kinds.Count >= MostRows)
            {
                cut = true;
                break;
            }
            if (i > last + 1) Row('…', "");
            last = i;
            var (kind, x, y) = steps[i];
            string line = kind == '-' ? a[x] : b[y], bare = line.TrimEnd('\r', '\n');
            if (bare.Length > 2000) bare = bare[..2000] + "…";
            int number = kind == '-' ? x + 1 : y + 1;
            Row(kind, number.ToString(CultureInfo.InvariantCulture).PadLeft(6) + " " + kind + " " + bare + (ends && kind != ' ' && bare.Length < line.Length ? " " + line[line.TrimEnd('\r', '\n').Length..].Replace('\r', '␍').Replace('\n', '␊') : ""));
        }
        return new LineDiff(kinds, text.ToString(), added, removed, cut);

        void Row(char kind, string line)
        {
            if (kinds.Count > 0) text.Append('\n');
            kinds.Add(kind);
            text.Append(kind == '…' ? "       …" : line);
        }
    }

    /// <summary>The lines with their ends.</summary>
    internal static List<string> Split(string text)
    {
        var lines = new List<string>();
        int start = 0;
        while (text.AsSpan(start).IndexOfAny('\r', '\n') is >= 0 and var n)
        {
            int end = start + n + (text[start + n] == '\r' && start + n + 1 < text.Length && text[start + n + 1] == '\n' ? 2 : 1);
            lines.Add(text[start..end]);
            start = end;
        }
        if (start < text.Length) lines.Add(text[start..]);
        return lines;
    }

    internal static List<(char Kind, int Before, int After)> Steps(List<string> a, List<string> b)
    {
        int head = 0, tail = 0;
        while (head < a.Count && head < b.Count && a[head] == b[head]) head++;
        while (tail < a.Count - head && tail < b.Count - head && a[^(tail + 1)] == b[^(tail + 1)]) tail++;
        var steps = new List<(char, int, int)>();
        for (int i = 0; i < head; i++) steps.Add((' ', i, i));
        // numbers instead of words: comparing them is quick
        var known = new Dictionary<string, int>(StringComparer.Ordinal);
        int Number(string line) => known.TryGetValue(line, out int n) ? n : known[line] = known.Count;
        int[] x = [.. a.Skip(head).Take(a.Count - head - tail).Select(Number)], y = [.. b.Skip(head).Take(b.Count - head - tail).Select(Number)];
        foreach (var (kind, i, j) in Middle(x, y)) steps.Add((kind, i + head, j + head));
        for (int i = tail; i > 0; i--) steps.Add((' ', a.Count - i, b.Count - i));
        return steps;
    }

    /// <summary>Myers' shortest way from one to the other.</summary>
    private static List<(char, int, int)> Middle(int[] a, int[] b)
    {
        var steps = new List<(char, int, int)>();
        int n = a.Length, m = b.Length, most = Math.Min(n + m, MostEdits);
        var v = new int[2 * most + 3];
        var trace = new List<int[]>();
        int mid = most + 1, found = -1;
        for (int d = 0; d <= most && found < 0; d++)
        {
            trace.Add(v[(mid - d - 1)..(mid + d + 2)]);
            for (int k = -d; k <= d; k += 2)
            {
                int i = k == -d || k != d && v[mid + k - 1] < v[mid + k + 1] ? v[mid + k + 1] : v[mid + k - 1] + 1;
                while (i < n && i - k < m && i >= 0 && i - k >= 0 && a[i] == b[i - k]) i++;
                v[mid + k] = i;
                if (i < n || i - k < m) continue;
                found = d;
                break;
            }
        }
        if (found < 0)
        {
            for (int i = 0; i < n; i++) steps.Add(('-', i, 0));
            for (int j = 0; j < m; j++) steps.Add(('+', n, j));
            return steps;
        }
        for (int d = found, i = n, j = m; d >= 0; d--)
        {
            var was = trace[d];          // places -d-1 … d+1
            int k = i - j, at = d + 1;
            bool down = k == -d || k != d && was[at + k - 1] < was[at + k + 1];
            int kBefore = down ? k + 1 : k - 1, iBefore = d == 0 ? 0 : was[at + kBefore], jBefore = d == 0 ? 0 : iBefore - kBefore;
            while (i > iBefore && j > jBefore && (d == 0 || i > (down ? iBefore : iBefore + 1))) steps.Add((' ', --i, --j));
            if (d == 0) break;
            if (down) steps.Add(('+', i, --j));
            else steps.Add(('-', --i, j));
        }
        steps.Reverse();
        return steps;
    }
}
