namespace DuplexScanPDF.Notes.History;

public enum DiffKind { Same, Removed, Added }

/// <summary>One line of a diff: line numbers count from 1 (0 = not in that side).</summary>
public sealed record DiffLine(DiffKind Kind, string Text, int OldLine, int NewLine);

/// <summary>A run of lines: changed lines with their context, or a folded run of unchanged lines (H4 A).</summary>
public sealed record DiffChunk(bool Folded, IReadOnlyList<DiffLine> Lines);

public sealed record LineDiffResult(IReadOnlyList<DiffLine> Lines, int Added, int Removed, bool TooDifferent)
{
    public bool Same => Added == 0 && Removed == 0;
}

/// <summary>LN4: line diff (Myers, own C#). Windows and Unix line breaks count as the same. Common lines at the start
/// and end are taken off first; past <see cref="MaxEdits"/> differences it stops and shows the whole old text removed
/// and the whole new text added (<see cref="LineDiffResult.TooDifferent"/>).</summary>
public static class LineDiff
{
    public const int MaxEdits = 2000;
    public const int Context = 3;

    public static string[] SplitLines(string text)
    {
        string t = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (t.Length == 0) return [];
        if (t.EndsWith('\n')) t = t[..^1];
        return t.Split('\n');
    }

    public static LineDiffResult Compare(string oldText, string newText) => Compare(SplitLines(oldText), SplitLines(newText));

    public static LineDiffResult Compare(string[] a, string[] b)
    {
        int start = 0;
        while (start < a.Length && start < b.Length && a[start] == b[start]) start++;
        int endA = a.Length, endB = b.Length;
        while (endA > start && endB > start && a[endA - 1] == b[endB - 1]) { endA--; endB--; }
        var lines = new List<DiffLine>(Math.Max(a.Length, b.Length) + 8);
        for (int i = 0; i < start; i++) lines.Add(new DiffLine(DiffKind.Same, a[i], i + 1, i + 1));
        bool tooDifferent = false;
        var middle = Middle(a, start, endA, b, start, endB);
        if (middle is null)
        {
            tooDifferent = true;
            for (int i = start; i < endA; i++) lines.Add(new DiffLine(DiffKind.Removed, a[i], i + 1, 0));
            for (int j = start; j < endB; j++) lines.Add(new DiffLine(DiffKind.Added, b[j], 0, j + 1));
        }
        else lines.AddRange(middle);
        for (int i = endA, j = endB; i < a.Length; i++, j++) lines.Add(new DiffLine(DiffKind.Same, a[i], i + 1, j + 1));
        return new LineDiffResult(lines, lines.Count(l => l.Kind == DiffKind.Added), lines.Count(l => l.Kind == DiffKind.Removed), tooDifferent);
    }

    /// <summary>Myers' shortest edit script over a[a0..a1) and b[b0..b1), keeping each round's furthest points
    /// (2d+1 numbers for round d) to walk back. Null past <see cref="MaxEdits"/>.</summary>
    private static List<DiffLine>? Middle(string[] a, int a0, int a1, string[] b, int b0, int b1)
    {
        int n = a1 - a0, m = b1 - b0;
        var result = new List<DiffLine>();
        if (n == 0 && m == 0) return result;
        var trace = new List<int[]>();
        int found = -1;
        for (int d = 0; d <= Math.Min(MaxEdits, n + m); d++)
        {
            var cur = new int[2 * d + 1];
            int[]? prev = d > 0 ? trace[d - 1] : null;
            for (int k = -d; k <= d; k += 2)
            {
                int x;
                if (d == 0) x = 0;
                else if (k == -d || (k != d && prev![k - 1 + d - 1] < prev[k + 1 + d - 1])) x = prev![k + 1 + d - 1];
                else x = prev![k - 1 + d - 1] + 1;
                int y = x - k;
                while (x < n && y < m && a[a0 + x] == b[b0 + y]) { x++; y++; }
                cur[k + d] = x;
                if (x >= n && y >= m) { found = d; break; }
            }
            trace.Add(cur);
            if (found >= 0) break;
        }
        if (found < 0) return null;
        int cx = n, cy = m;
        var back = new List<DiffLine>();
        for (int d = found; d > 0; d--)
        {
            int k = cx - cy;
            var prev = trace[d - 1];
            int prevK = k == -d || (k != d && prev[k - 1 + d - 1] < prev[k + 1 + d - 1]) ? k + 1 : k - 1;
            int prevX = prev[prevK + d - 1], prevY = prevX - prevK;
            while (cx > prevX && cy > prevY) { cx--; cy--; back.Add(new DiffLine(DiffKind.Same, a[a0 + cx], a0 + cx + 1, b0 + cy + 1)); }
            if (prevK == k + 1) { cy--; back.Add(new DiffLine(DiffKind.Added, b[b0 + cy], 0, b0 + cy + 1)); }
            else { cx--; back.Add(new DiffLine(DiffKind.Removed, a[a0 + cx], a0 + cx + 1, 0)); }
        }
        while (cx > 0 && cy > 0) { cx--; cy--; back.Add(new DiffLine(DiffKind.Same, a[a0 + cx], a0 + cx + 1, b0 + cy + 1)); }
        back.Reverse();
        return back;
    }

    /// <summary>H4 A: changed lines with <paramref name="context"/> unchanged lines before and after; the other unchanged
    /// lines become folded chunks (the screen can open them).</summary>
    public static IReadOnlyList<DiffChunk> Fold(IReadOnlyList<DiffLine> lines, int context = Context)
    {
        var keep = new bool[lines.Count];
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].Kind == DiffKind.Same) continue;
            for (int j = Math.Max(0, i - context); j <= Math.Min(lines.Count - 1, i + context); j++) keep[j] = true;
        }
        var chunks = new List<DiffChunk>();
        int s = 0;
        while (s < lines.Count)
        {
            bool shown = keep[s];
            int e = s;
            while (e < lines.Count && keep[e] == shown) e++;
            chunks.Add(new DiffChunk(!shown, lines.Skip(s).Take(e - s).ToList()));
            s = e;
        }
        return chunks;
    }
}
