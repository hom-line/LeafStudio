namespace DuplexScanPDF.Imaging;

public readonly record struct Pt(double X, double Y)
{
    public static Pt operator +(Pt a, Pt b) => new(a.X + b.X, a.Y + b.Y);
    public static Pt operator -(Pt a, Pt b) => new(a.X - b.X, a.Y - b.Y);
    public static Pt operator *(Pt a, double k) => new(a.X * k, a.Y * k);
    public double Length => Math.Sqrt(X * X + Y * Y);
    public static double Cross(Pt a, Pt b) => a.X * b.Y - a.Y * b.X;
    public static double Distance(Pt a, Pt b) => (a - b).Length;
}

/// <summary>A document outline: corners in the order top-left, top-right, bottom-right, bottom-left (image pixels).</summary>
public sealed record Quad(Pt TopLeft, Pt TopRight, Pt BottomRight, Pt BottomLeft)
{
    public Pt[] Corners => [TopLeft, TopRight, BottomRight, BottomLeft];

    public static Quad FromCorners(IReadOnlyList<Pt> c) => new(c[0], c[1], c[2], c[3]);

    /// <summary>Puts any four points into top-left, top-right, bottom-right, bottom-left order: sorted by angle around
    /// their centre, then rotated so the first is the one nearest the top-left (smallest x + y).</summary>
    public static Quad Ordered(IReadOnlyList<Pt> points)
    {
        if (points.Count != 4) throw new ArgumentException("four points", nameof(points));
        var c = new Pt(points.Average(p => p.X), points.Average(p => p.Y));
        var byAngle = points.OrderBy(p => Math.Atan2(p.Y - c.Y, p.X - c.X)).ToList();
        int first = 0;
        for (int i = 1; i < 4; i++)
            if (byAngle[i].X + byAngle[i].Y < byAngle[first].X + byAngle[first].Y) first = i;
        var o = Enumerable.Range(0, 4).Select(i => byAngle[(first + i) % 4]).ToArray();
        return new(o[0], o[1], o[2], o[3]);
    }

    /// <summary>True when the four corners, in this order, make a convex quadrilateral that does not cross itself.</summary>
    public bool IsConvex
    {
        get
        {
            var c = Corners;
            int sign = 0;
            for (int i = 0; i < 4; i++)
            {
                double z = Pt.Cross(c[(i + 1) % 4] - c[i], c[(i + 2) % 4] - c[(i + 1) % 4]);
                if (Math.Abs(z) < 1e-9) return false;
                int s = Math.Sign(z);
                if (sign == 0) sign = s;
                else if (s != sign) return false;
            }
            return true;
        }
    }

    public double Area
    {
        get
        {
            var c = Corners;
            double a = 0;
            for (int i = 0; i < 4; i++) a += Pt.Cross(c[i], c[(i + 1) % 4]);
            return Math.Abs(a) / 2;
        }
    }

    public Quad Scale(double k) => new(TopLeft * k, TopRight * k, BottomRight * k, BottomLeft * k);

    public bool Contains(Pt p)
    {
        var c = Corners;
        int sign = 0;
        for (int i = 0; i < 4; i++)
        {
            int s = Math.Sign(Pt.Cross(c[(i + 1) % 4] - c[i], p - c[i]));
            if (s == 0) continue;
            if (sign == 0) sign = s;
            else if (s != sign) return false;
        }
        return true;
    }
}

/// <summary>A 3 x 3 projective transform (row-major, h[8] normalised to 1).</summary>
public sealed class Homography
{
    private readonly double[] _h;
    private Homography(double[] h) => _h = h;

    public Pt Apply(Pt p)
    {
        double w = _h[6] * p.X + _h[7] * p.Y + _h[8];
        return new((_h[0] * p.X + _h[1] * p.Y + _h[2]) / w, (_h[3] * p.X + _h[4] * p.Y + _h[5]) / w);
    }

    public double[] Values => (double[])_h.Clone();

    /// <summary>The transform taking each <paramref name="from"/> point onto the matching <paramref name="to"/> point.</summary>
    public static Homography Map(IReadOnlyList<Pt> from, IReadOnlyList<Pt> to)
    {
        var a = new double[8, 9];
        for (int i = 0; i < 4; i++)
        {
            double x = from[i].X, y = from[i].Y, u = to[i].X, v = to[i].Y;
            int r = 2 * i;
            a[r, 0] = x; a[r, 1] = y; a[r, 2] = 1; a[r, 6] = -u * x; a[r, 7] = -u * y; a[r, 8] = u;
            a[r + 1, 3] = x; a[r + 1, 4] = y; a[r + 1, 5] = 1; a[r + 1, 6] = -v * x; a[r + 1, 7] = -v * y; a[r + 1, 8] = v;
        }
        for (int col = 0; col < 8; col++)
        {
            int pivot = col;
            for (int r = col + 1; r < 8; r++) if (Math.Abs(a[r, col]) > Math.Abs(a[pivot, col])) pivot = r;
            if (Math.Abs(a[pivot, col]) < 1e-12) throw new InvalidOperationException("degenerate quadrilateral");
            if (pivot != col) for (int k = 0; k < 9; k++) (a[col, k], a[pivot, k]) = (a[pivot, k], a[col, k]);
            for (int r = 0; r < 8; r++)
            {
                if (r == col) continue;
                double f = a[r, col] / a[col, col];
                if (f == 0) continue;
                for (int k = col; k < 9; k++) a[r, k] -= f * a[col, k];
            }
        }
        var h = new double[9];
        for (int i = 0; i < 8; i++) h[i] = a[i, 8] / a[i, i];
        h[8] = 1;
        return new(h);
    }
}
