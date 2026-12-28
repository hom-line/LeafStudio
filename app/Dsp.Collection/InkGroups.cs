namespace DuplexScanPDF.Collection;

// S4.14a (S4_14_SMART_INK_SPEC 2.1): handwriting stroke groups, the Tk version's smart_ink_group.py and the group
// parts of annotation_editor.py (_annot_group_record, _annot_ink_group_members, _annot_group_navigate,
// _annot_group_text_dialog, _annot_group_split_at_dialog). "Not OCR": grouping is time, brush and distance only.
// Contract by Claude; bodies by the implementing branch. T119 compares with tools/s414a_reference.py.

/// <summary>smart_ink_group.StrokeEnvelope. <paramref name="Box"/>: left, top, right, bottom (page fractions).</summary>
public sealed record StrokeEnvelope(string PageUid, (double Left, double Top, double Right, double Bottom) Box,
    long StartedMs, long FinishedMs, string Brush, string GroupId);

/// <summary>One drawing call of smart_ink_group.image_of_strokes (a review picture on a white background):
/// <paramref name="Op"/> "line" (the points, width) or "ellipse" (a one-point stroke: Points[0] and Points[1] are
/// the box corners). Pixel coordinates as Python's round() gives them (half to even).</summary>
public sealed record StrokePreviewOp(string Op, IReadOnlyList<(int X, int Y)> Points, string Color, int Width);

public static class InkGroups
{
    /// <summary>annotation_editor _ink_group_pause_ms default (the brush settings dialog's 筆畫間隔（毫秒）).</summary>
    public const int DefaultPauseMs = 1100;
    /// <summary>_annot_group_highlight: the dashed box around a group of two or more strokes, its offset (screen
    /// pixels), colour and how long it stays after a stroke joins.</summary>
    public const double HighlightOffset = 6;
    public const string HighlightColor = "#7baede";
    public const int HighlightMs = 1400;

    /// <summary>smart_ink_group.reference_page_size: the page picture scaled so its long side is 1100; (850, 1100) for a
    /// size that is not finite and positive.</summary>
    public static (double Width, double Height) ReferencePageSize(double width, double height)
    {
        if (!(double.IsFinite(width) && width > 0 && double.IsFinite(height) && height > 0)) return (850.0, 1100.0);
        double factor = 1100.0 / Math.Max(width, height);
        return (width * factor, height * factor);
    }

    /// <summary>smart_ink_group.should_join with <paramref name="pagePx"/> (normally <see cref="ReferencePageSize"/>).</summary>
    public static bool ShouldJoin(StrokeEnvelope previous, StrokeEnvelope current, (double Width, double Height) pagePx, int maxPauseMs = DefaultPauseMs)
    {
        if (previous.PageUid != current.PageUid || previous.Brush != current.Brush || previous.Brush is not ("pen" or "pencil")) return false;
        long dt = current.StartedMs - previous.FinishedMs;
        if (dt < -40 || dt > maxPauseMs) return false;
        double w = Math.Max(1.0, pagePx.Width), h = Math.Max(1.0, pagePx.Height);
        var a = previous.Box;
        var b = current.Box;
        if (Math.Max((a.Right - a.Left) * w, (a.Bottom - a.Top) * h) > 280 || Math.Max((b.Right - b.Left) * w, (b.Bottom - b.Top) * h) > 280)
            return false;
        double xgap = Gap(a.Left, a.Right, b.Left, b.Right) * w;
        double ygap = Gap(a.Top, a.Bottom, b.Top, b.Bottom) * h;
        double cxDiff = Math.Abs((a.Left + a.Right - b.Left - b.Right) * w / 2);
        double cyDiff = Math.Abs((a.Top + a.Bottom - b.Top - b.Bottom) * h / 2);
        double widthA = Math.Max(6.0, (a.Right - a.Left) * w), widthB = Math.Max(6.0, (b.Right - b.Left) * w);
        double heightA = Math.Max(6.0, (a.Bottom - a.Top) * h), heightB = Math.Max(6.0, (b.Bottom - b.Top) * h);
        double tolX = Math.Min(58.0, Math.Max(19.0, .6 * Math.Max(widthA, widthB)));
        double tolY = Math.Min(52.0, Math.Max(17.0, .55 * Math.Max(heightA, heightB)));
        if (xgap > tolX || ygap > tolY) return false;
        if (xgap > 0 && ygap > 0 && double.Hypot(cxDiff, cyDiff) > 100) return false;
        return true;
    }

    private static double Gap(double a0, double a1, double b0, double b1) => Math.Max(0.0, Math.Max(b0 - a1, a0 - b1));

    /// <summary>smart_ink_group.group_box: the union of the boxes, null for none.</summary>
    public static (double Left, double Top, double Right, double Bottom)? GroupBox(IEnumerable<StrokeEnvelope> envelopes)
    {
        var boxes = envelopes.Select(e => e.Box).ToList();
        if (boxes.Count == 0) return null;
        return (boxes.Min(b => b.Left), boxes.Min(b => b.Top), boxes.Max(b => b.Right), boxes.Max(b => b.Bottom));
    }

    /// <summary>smart_ink_group.annotation_envelope of an object.</summary>
    public static StrokeEnvelope Envelope(PageObject o) =>
        new(o.PageUid, (o.X - o.W / 2, o.Y - o.H / 2, o.X + o.W / 2, o.Y + o.H / 2), o.InkStartedMs, o.InkFinishedMs,
            o.Brush, o.InkGroupId ?? "");

    /// <summary>smart_ink_group.page_handwriting_groups: the page's pen and pencil strokes in groups (document order of
    /// each group's first stroke; a stroke without group id is its own group). <paramref name="pageUid"/> null: every page.</summary>
    public static IReadOnlyList<IReadOnlyList<PageObject>> PageGroups(IReadOnlyList<PageObject> objects, string? pageUid)
    {
        var groups = new List<List<PageObject>>();
        var keys = new Dictionary<(string, string, string), int>();
        foreach (var a in objects)
        {
            if (a.Kind != "ink" || a.Brush is not ("pen" or "pencil")) continue;
            if (pageUid is not null && a.PageUid != pageUid) continue;
            string gid = a.InkGroupId ?? "";
            var key = gid.Length > 0 ? (a.PageUid, "g", gid) : (a.PageUid, "u", a.Id);
            if (!keys.TryGetValue(key, out int i))
            {
                i = groups.Count;
                keys[key] = i;
                groups.Add([]);
            }
            groups[i].Add(a);
        }
        return groups;
    }

    /// <summary>smart_ink_group.split_strokes_at: the first <paramref name="count"/> and the rest; null when count is
    /// not 1 .. n-1 (Tk raises ValueError).</summary>
    public static (IReadOnlyList<T> First, IReadOnlyList<T> Second)? Split<T>(IReadOnlyList<T> items, int count)
    {
        if (count < 1 || count >= items.Count) return null;
        return (items.Take(count).ToList(), items.Skip(count).ToList());
    }

    /// <summary>_annot_ink_group_members: two or more selected ink objects on the page are the group; else the anchor
    /// (the one selected ink object, or the page's last ink object) and every ink object on the page with its group id
    /// (none: the anchor alone). Document order.</summary>
    public static IReadOnlyList<PageObject> Members(IReadOnlyList<PageObject> objects, string pageUid, IReadOnlyCollection<string> selectedIds)
    {
        var strokes = objects.Where(a => a.PageUid == pageUid && a.Kind == "ink").ToList();
        var chosen = strokes.Where(a => selectedIds.Contains(a.Id)).ToList();
        if (chosen.Count > 1) return chosen;
        var anchor = chosen.Count > 0 ? chosen[0] : strokes.Count > 0 ? strokes[^1] : null;
        if (anchor is null) return [];
        string gid = anchor.InkGroupId ?? "";
        if (gid.Length == 0) return [anchor];
        return strokes.Where(a => (a.InkGroupId ?? "") == gid).ToList();
    }

    /// <summary>_annot_group_navigate: the index (into <see cref="PageGroups"/> of the page) of the next
    /// (<paramref name="delta"/> &gt; 0) or previous group after the first group holding a selected id, wrapping; with
    /// none selected the first (next) or last (previous) group; null when the page has no groups.</summary>
    public static int? Navigate(IReadOnlyList<PageObject> objects, string pageUid, IReadOnlyCollection<string> selectedIds, int delta)
    {
        var groups = PageGroups(objects, pageUid);
        if (groups.Count == 0) return null;
        int current = -1;
        for (int i = 0; i < groups.Count && current < 0; i++)
            if (groups[i].Any(a => selectedIds.Contains(a.Id))) current = i;
        if (current < 0) return delta > 0 ? 0 : groups.Count - 1;
        int n = groups.Count;
        return ((current + (delta > 0 ? 1 : -1)) % n + n) % n;
    }

    /// <summary>_annot_group_text_dialog save(): the text object's centre and size (page fractions) for the group box
    /// and the typed text; <paramref name="replace"/> puts it over the strokes, else under them (above when there is
    /// no room below).</summary>
    public static (double X, double Y, double W, double H) TextPlacement((double Left, double Top, double Right, double Bottom) box, string text, bool replace)
    {
        var (x0, y0, x1, y1) = box;
        int length = PyLength(text);
        double width = Math.Max(.09, Math.Min(Math.Min(.80, x1 - x0 + .025), Math.Max(.025 * length, x1 - x0 + .025)));
        double height = Math.Max(.048, Math.Min(.16, y1 - y0 + .02));
        double x = Math.Min(1 - width / 2, Math.Max(width / 2, (x0 + x1) / 2));
        double y = Math.Min(1 - height / 2, Math.Max(height / 2, replace ? (y0 + y1) / 2 : y1 + .017 + height / 2));
        if (!replace && y1 + .017 + height > 1.0) y = Math.Max(height / 2, y0 - .017 - height / 2);
        return (x, y, width, height);
    }

    /// <summary>Python len(): code points, not UTF-16 units.</summary>
    internal static int PyLength(string s)
    {
        int n = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) i++;
            n++;
        }
        return n;
    }

    /// <summary>smart_ink_group.image_of_strokes(strokes, size, padding) as drawing calls (only ink objects count;
    /// none: no calls).</summary>
    public static IReadOnlyList<StrokePreviewOp> Preview(IReadOnlyList<PageObject> strokes, int width = 340, int height = 125, int padding = 12)
    {
        var raw = new List<(PageObject A, List<(double X, double Y)> Pts)>();
        foreach (var a in strokes)
        {
            if (a.Kind != "ink") continue;
            var pts = (a.Points ?? []).Select(p => (X: a.X - a.W / 2 + p.X * a.W, Y: a.Y - a.H / 2 + p.Y * a.H)).ToList();
            if (pts.Count > 0) raw.Add((a, pts));
        }
        var ops = new List<StrokePreviewOp>();
        if (raw.Count == 0) return ops;
        double x0 = raw.Min(r => r.Pts.Min(p => p.X)), x1 = raw.Max(r => r.Pts.Max(p => p.X));
        double y0 = raw.Min(r => r.Pts.Min(p => p.Y)), y1 = raw.Max(r => r.Pts.Max(p => p.Y));
        double w = Math.Max(.008, x1 - x0), h = Math.Max(.008, y1 - y0);
        double fit = Math.Min((width - 2.0 * padding) / w, (height - 2.0 * padding) / h);
        double left = (width - w * fit) / 2, top = (height - h * fit) / 2;
        foreach (var (a, pts) in raw)
        {
            var xy = pts.Select(p => ((int)PyMath.Round(left + (p.X - x0) * fit), (int)PyMath.Round(top + (p.Y - y0) * fit))).ToList();
            int lw = (int)Math.Max(1, Math.Min(5, PyMath.Round(a.StrokeWidth)));
            if (xy.Count == 1)
                ops.Add(new StrokePreviewOp("ellipse", [xy[0], (xy[0].Item1 + lw, xy[0].Item2 + lw)], a.Stroke, lw));
            else
                ops.Add(new StrokePreviewOp("line", xy, a.Stroke, lw));
        }
        return ops;
    }
}
