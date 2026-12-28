namespace DuplexScanPDF.Collection;

/// <summary>S4.3a (S4_3A_EDIT_SPEC 3.2): turning and mirroring a page, the Tk version's page_tools. A page's state is
/// "mirror (horizontal, vertical) first, then turn clockwise"; an operation is composed in display coordinates and the
/// new state is found by looking up three probe points among the eight states (the Tk version's way of avoiding the
/// mirror-after-turn mix-up). The objects on a page follow it (transform_annotation_data).
/// app/Collection.Tests E1, E2 compare every case with tools/s43_reference.py.</summary>
public static class PageTransform
{
    /// <summary>The page operations: turn 90 / 270 clockwise, mirror horizontally ("h") or vertically ("v").</summary>
    public static readonly IReadOnlyList<(int Rotate, string? Mirror)> Operations = [(90, null), (270, null), (0, "h"), (0, "v")];

    private static int Mod360(int v) => (v % 360 + 360) % 360;

    /// <summary>transform_point: a point of the page (fractions) after mirroring, then <paramref name="angle"/>
    /// clockwise in quarter turns.</summary>
    public static (double X, double Y) Point(double x, double y, int angle = 0, bool mirrorH = false, bool mirrorV = false)
    {
        if (mirrorH) x = 1 - x;
        if (mirrorV) y = 1 - y;
        for (int i = 0; i < Mod360(angle) / 90; i++) (x, y) = (1 - y, x);
        return (x, y);
    }

    /// <summary>next_transform_state: the state after applying (<paramref name="rotate"/>, <paramref name="mirror"/>)
    /// in display coordinates to a page in state (<paramref name="rotation"/>, <paramref name="mirrorH"/>,
    /// <paramref name="mirrorV"/>). BAD_ARGUMENT for a rotate that is not a quarter turn or an unknown mirror.</summary>
    public static (int Rotation, bool MirrorH, bool MirrorV) Next(int rotation, bool mirrorH, bool mirrorV, int rotate = 0, string? mirror = null)
    {
        Check(rotate, mirror);
        int old = Mod360(rotation);
        (double X, double Y) Combined(double x, double y)
        {
            var p = Point(x, y, old, mirrorH, mirrorV);
            return Point(p.X, p.Y, rotate, mirror == "h", mirror == "v");
        }
        (double, double)[] probes = [(0, 0), (1, 0), (0, 1)];
        var desired = probes.Select(p => Combined(p.Item1, p.Item2)).ToArray();
        foreach (int r in new[] { 0, 90, 180, 270 })
            foreach (bool h in new[] { false, true })
                foreach (bool v in new[] { false, true })
                    if (probes.Select(p => Point(p.Item1, p.Item2, r, h, v)).SequenceEqual(desired))
                        return (r, h, v);
        throw new InvalidOperationException("unsupported page transformation");
    }

    /// <summary><see cref="Next(int, bool, bool, int, string?)"/> on a page.</summary>
    public static PageItem Next(PageItem page, int rotate = 0, string? mirror = null)
    {
        var (r, h, v) = Next(page.PageRotation, page.MirrorH, page.MirrorV, rotate, mirror);
        return page with { PageRotation = r, MirrorH = h, MirrorV = v };
    }

    /// <summary>transform_annotation_data: an object of a page that is turned by <paramref name="angle"/> after being
    /// mirrored. The centre moves with the page; width and height swap on a quarter turn; points (fractions of the
    /// box) move the same way; a shape's, picture's or text's angle follows the page (a stroke's and a mosaic's angle
    /// is not used). One difference from the Tk version: a stroke keeps its pressure and time (the Tk version drops
    /// them, so a turned pen stroke lost its varying width).</summary>
    public static PageObject Object(PageObject o, int angle = 0, bool mirrorH = false, bool mirrorV = false)
    {
        var (x, y) = Point(o.X, o.Y, angle, mirrorH, mirrorV);
        o = o with { X = x, Y = y };
        if (Mod360(angle) % 180 != 0) o = o with { W = o.H, H = o.W };
        if (o.Points is { Count: > 0 } points)
        {
            o = o with
            {
                Points = points.Select(p =>
                {
                    var (px, py) = Point(p.X, p.Y, angle, mirrorH, mirrorV);
                    return p with { X = px, Y = py };
                }).ToArray(),
            };
        }
        // S4.8b2: a corrected OCR line's box turns with the page (its four corners, then the box around them)
        if (o.Correction is { } c)
        {
            var corners = new[] { (c.Left, c.Top), (c.Right, c.Top), (c.Right, c.Bottom), (c.Left, c.Bottom) }
                .Select(p => Point(p.Item1, p.Item2, angle, mirrorH, mirrorV)).ToArray();
            o = o with
            {
                Correction = c with
                {
                    Left = corners.Min(p => p.Item1), Top = corners.Min(p => p.Item2),
                    Right = corners.Max(p => p.Item1), Bottom = corners.Max(p => p.Item2),
                },
            };
        }
        if (o.Kind is not ("ink" or "mosaic"))
        {
            int a = o.Angle;
            if (mirrorH) a = Mod360(180 - a);
            if (mirrorV) a = Mod360(-a);
            o = o with { Angle = Mod360(a + angle) };
        }
        return o;
    }

    /// <summary>One page operation on an object (what _change_page_transform does to each object of the page).</summary>
    public static PageObject Object(PageObject o, int rotate, string? mirror)
    {
        Check(rotate, mirror);
        return Object(o, rotate, mirror == "h", mirror == "v");
    }

    private static void Check(int rotate, string? mirror)
    {
        if (Mod360(rotate) % 90 != 0 || mirror is not (null or "h" or "v"))
            throw new CollectionException("BAD_ARGUMENT", "transform");
    }
}
