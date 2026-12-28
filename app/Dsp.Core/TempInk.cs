namespace DuplexScanPDF.Dsp;

/// <summary>One stroke of presenter ink: its colour ("#rrggbb"), its width in screen pixels and its points (in
/// whatever coordinates the caller uses; the ⑤ report screen uses fractions of the page, D163).</summary>
public sealed record InkStroke(string Colour, double Width, IReadOnlyList<(double X, double Y)> Points);

/// <summary>S4.12 (spec `_handoff/S4_12_REPORT_SPEC_zh_TW.md`): modes_core.TempInk, BLANK, WIDTHS and format_timer.
/// Presenter ink per page, in memory only. There is deliberately no way to save, serialise or export it
/// (<see cref="Exportable"/> is always false; T104 checks the type has no such member and writes no file).
/// Pages are 0-based indexes. Contract and body by Claude (D166 B).</summary>
public sealed class TempInk
{
    /// <summary>One stroke while it can still grow (the Tk version's dict with a points list).</summary>
    private sealed class Live(string colour, double width)
    {
        public readonly string Colour = colour;
        public readonly double Width = width;
        public readonly List<(double X, double Y)> Points = [];
    }

    private Dictionary<int, List<Live>> _pages = [];

    /// <summary>modes_core: the pen colours of the report toolbar (紅筆, 藍筆).</summary>
    public const string Red = "#e53935", Blue = "#1e88e5";
    /// <summary>modes_core.WIDTHS: thin 3, thick 8 (screen pixels).</summary>
    public const double Thin = 3, Thick = 8;
    /// <summary>TempInk.start's default width.</summary>
    public const double DefaultWidth = 4;
    /// <summary>TempInk.erase_at's default radius.</summary>
    public const double EraseRadius = 8;

    /// <summary>Always false (modes_core.TempInk.exportable).</summary>
    public static bool Exportable => false;

    /// <summary>A new stroke on <paramref name="page"/> starting at (x, y).</summary>
    public void Start(int page, double x, double y, string colour = Red, double width = DefaultWidth)
    {
        if (!_pages.TryGetValue(page, out var strokes)) _pages[page] = strokes = [];
        var live = new Live(colour, width);
        live.Points.Add((x, y));
        strokes.Add(live);
    }

    /// <summary>Adds (x, y) to the last stroke of <paramref name="page"/>; nothing when the page has no stroke.</summary>
    public void Extend(int page, double x, double y)
    {
        if (_pages.TryGetValue(page, out var strokes) && strokes.Count > 0) strokes[^1].Points.Add((x, y));
    }

    /// <summary>A copy of the strokes of <paramref name="page"/>, oldest first (empty when none).</summary>
    public IReadOnlyList<InkStroke> Strokes(int page) =>
        _pages.TryGetValue(page, out var strokes) ? strokes.Select(s => new InkStroke(s.Colour, s.Width, s.Points.ToArray())).ToList() : [];

    /// <summary>Removes the last stroke of <paramref name="page"/>, if any.</summary>
    public void Undo(int page)
    {
        if (_pages.TryGetValue(page, out var strokes) && strokes.Count > 0) strokes.RemoveAt(strokes.Count - 1);
    }

    /// <summary>Removes the strokes of <paramref name="page"/>, or of every page when null.</summary>
    public void Clear(int? page = null)
    {
        if (page is { } p) _pages.Remove(p);
        else _pages.Clear();
    }

    /// <summary>The number of strokes on all pages.</summary>
    public int Count => _pages.Values.Sum(v => v.Count);

    /// <summary>TempInk.erase_at: removes the topmost stroke that passes within <paramref name="radius"/> plus half its
    /// width of (x, y); true when one was removed. Distances are measured to each segment (a one-point stroke: to the
    /// point). The stored points are multiplied by <paramref name="scaleX"/> and <paramref name="scaleY"/> first, so a
    /// caller that stores fractions of the page passes the page size in pixels and (x, y) in pixels; with the default
    /// 1, 1 this is exactly the Tk version.</summary>
    public bool EraseAt(int page, double x, double y, double radius = EraseRadius, double scaleX = 1, double scaleY = 1)
    {
        if (!_pages.TryGetValue(page, out var strokes)) return false;
        for (int i = strokes.Count - 1; i >= 0; i--)
        {
            var pts = strokes[i].Points;
            double reach = radius + strokes[i].Width / 2.0;
            // zip(pts, pts[1:] or pts): consecutive pairs, or each point with itself for a one-point stroke
            int pairs = pts.Count > 1 ? pts.Count - 1 : pts.Count;
            for (int k = 0; k < pairs; k++)
            {
                var a = pts[k];
                var b = pts.Count > 1 ? pts[k + 1] : pts[k];
                if (SegmentDistance(x, y, a.X * scaleX, a.Y * scaleY, b.X * scaleX, b.Y * scaleY) <= reach)
                {
                    strokes.RemoveAt(i);
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>modes_core._segment_distance.</summary>
    private static double SegmentDistance(double px, double py, double ax, double ay, double bx, double by)
    {
        double dx = bx - ax, dy = by - ay;
        if (dx == 0 && dy == 0) return Math.Sqrt((px - ax) * (px - ax) + (py - ay) * (py - ay));
        double t = Math.Max(0.0, Math.Min(1.0, ((px - ax) * dx + (py - ay) * dy) / (dx * dx + dy * dy)));
        double ex = px - ax - t * dx, ey = py - ay - t * dy;
        return Math.Sqrt(ex * ex + ey * ey);
    }

    /// <summary>TempInk.insert_page: a page was inserted at <paramref name="at"/>; the strokes of that page and every
    /// later page move one page on.</summary>
    public void InsertPage(int at) => _pages = _pages.ToDictionary(kv => kv.Key >= at ? kv.Key + 1 : kv.Key, kv => kv.Value);

    /// <summary>modes_core.format_timer: whole seconds (truncated, at least 0) as "mm:ss", or "h:mm:ss" from one hour.</summary>
    public static string FormatTimer(double seconds)
    {
        long s = Math.Max(0, (long)Math.Truncate(seconds));
        long h = s / 3600, rest = s % 3600, m = rest / 60, sec = rest % 60;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        return h > 0 ? string.Format(inv, "{0}:{1:00}:{2:00}", h, m, sec) : string.Format(inv, "{0:00}:{1:00}", m, sec);
    }
}
