namespace DuplexScanPDF.Imaging.Enhance;

/// <summary>S5.1e2: the Pillow 13 pieces GlyphSense draws its small "L" masks with (ImageDraw line width 2, point,
/// the 3x3 ellipse, MaxFilter, BILINEAR / BICUBIC resize, getbbox / crop / paste). Images are row-major bytes.
/// Checked against Pillow itself, exhaustively on 40x40 (T216).</summary>
public static class PillowGlyph
{
    private const int PrecisionBits = 32 - 8 - 2;

    // ------------------------------------------------------------------ ImageDraw
    /// <summary>ImagingDrawPoint for an 8-bit image.</summary>
    public static void Point(byte[] image, int width, int height, int x, int y, byte ink)
    {
        if ((uint)x < (uint)width && (uint)y < (uint)height) image[y * width + x] = ink;
    }

    private static void HLine(byte[] image, int width, int height, int x0, int y, int x1, byte ink)
    {
        if (y < 0 || y >= height) return;
        if (x0 < 0) x0 = 0;
        else if (x0 >= width) return;
        if (x1 < 0) return;
        if (x1 >= width) x1 = width - 1;
        for (int x = x0; x <= x1; x++) image[y * width + x] = ink;
    }

    /// <summary>ImageDraw.line with one segment: draw_lines truncates the coordinates to int, then a width of 1 is
    /// ImagingDrawLine and a wider line ImagingDrawWideLine (a filled polygon).</summary>
    public static void Line(byte[] image, int width, int height, double x0, double y0, double x1, double y1, int lineWidth, byte ink)
    {
        if (lineWidth <= 1) throw new NotSupportedException("GlyphSense draws its masks with width 2.");
        WideLine(image, width, height, (int)x0, (int)y0, (int)x1, (int)y1, lineWidth, ink);
    }

    /// <summary>ImageDraw.line(points, width): every segment (no joint below width 5).</summary>
    public static void Polyline(byte[] image, int width, int height, IReadOnlyList<(double X, double Y)> points, int lineWidth, byte ink)
    {
        for (int i = 0; i + 1 < points.Count; i++)
            Line(image, width, height, points[i].X, points[i].Y, points[i + 1].X, points[i + 1].Y, lineWidth, ink);
    }

    /// <summary>ImageDraw.ellipse((x-1, y-1, x+1, y+1), fill): Pillow fills a plus of 5 pixels.</summary>
    public static void Ellipse3(byte[] image, int width, int height, int x, int y, byte ink)
    {
        Point(image, width, height, x, y - 1, ink);
        Point(image, width, height, x - 1, y, ink);
        Point(image, width, height, x, y, ink);
        Point(image, width, height, x + 1, y, ink);
        Point(image, width, height, x, y + 1, ink);
    }

    private struct Edge
    {
        public int X0, Y0, XMin, YMin, XMax, YMax;
        public float Dx;
    }

    private static Edge MakeEdge(int x0, int y0, int x1, int y1)
    {
        var e = new Edge { X0 = x0, Y0 = y0 };
        (e.XMin, e.XMax) = x0 <= x1 ? (x0, x1) : (x1, x0);
        (e.YMin, e.YMax) = y0 <= y1 ? (y0, y1) : (y1, y0);
        e.Dx = y0 == y1 ? 0f : (float)(x1 - x0) / (y1 - y0);
        return e;
    }

    private static int RoundUp(double f) => (int)(f >= 0.0 ? Math.Floor(f + 0.5f) : -Math.Floor(Math.Abs(f) + 0.5f));
    private static int RoundDown(double f) => (int)(f >= 0.0 ? Math.Ceiling(f - 0.5f) : -Math.Ceiling(Math.Abs(f) - 0.5f));

    private static void WideLine(byte[] image, int width, int height, int x0, int y0, int x1, int y1, int lineWidth, byte ink)
    {
        int dx = x1 - x0, dy = y1 - y0;
        if (dx == 0 && dy == 0)
        {
            Point(image, width, height, x0, y0, ink);
            return;
        }
        double big = double.Hypot(dx, dy);
        double small = (lineWidth - 1) / 2.0;
        double ratioMax = RoundUp(small) / big;
        double ratioMin = RoundDown(small) / big;
        int dxmin = RoundDown(ratioMin * dy), dxmax = RoundDown(ratioMax * dy);
        int dymin = RoundDown(ratioMin * dx), dymax = RoundDown(ratioMax * dx);
        int[,] v =
        {
            { x0 - dxmin, y0 + dymax }, { x1 - dxmin, y1 + dymax },
            { x1 + dxmax, y1 - dymin }, { x0 + dxmax, y0 - dymin },
        };
        var edges = new Edge[4];
        for (int i = 0; i < 4; i++)
            edges[i] = MakeEdge(v[i, 0], v[i, 1], v[(i + 1) % 4, 0], v[(i + 1) % 4, 1]);
        Polygon(image, width, height, edges, ink);
    }

    /// <summary>polygon_generic (no alpha): horizontal edges, then a scan line with Pillow's corner rules.</summary>
    private static void Polygon(byte[] image, int width, int height, Edge[] e, byte ink)
    {
        int ymin = height - 1, ymax = 0;
        var table = new List<int>();
        for (int i = 0; i < e.Length; i++)
        {
            if (ymin > e[i].YMin) ymin = e[i].YMin;
            if (ymax < e[i].YMax) ymax = e[i].YMax;
            if (e[i].YMin == e[i].YMax)
            {
                HLine(image, width, height, e[i].XMin, e[i].YMin, e[i].XMax, ink);
                continue;
            }
            table.Add(i);
        }
        if (ymin < 0) ymin = 0;
        if (ymax > height) ymax = height;
        var xx = new float[table.Count * 2];
        for (; ymin <= ymax; ymin++)
        {
            int j = 0;
            for (int i = 0; i < table.Count; i++)
            {
                ref Edge current = ref e[table[i]];
                if (ymin < current.YMin || ymin > current.YMax) continue;
                xx[j++] = (ymin - current.Y0) * current.Dx + current.X0;
                if (ymin == current.YMax && ymin < ymax)
                {
                    xx[j] = xx[j - 1];
                    j++;
                }
                else if (current.Dx != 0 && j % 2 == 1 && MathF.Round(xx[j - 1], MidpointRounding.AwayFromZero) == xx[j - 1])
                {
                    for (int k = 0; k < i; k++)
                    {
                        ref Edge other = ref e[table[k]];
                        if ((current.Dx > 0 && other.Dx <= 0) || (current.Dx < 0 && other.Dx >= 0)) continue;
                        if (MathF.Round(xx[j - 1], MidpointRounding.AwayFromZero) ==
                            MathF.Round((ymin - other.Y0) * other.Dx + other.X0, MidpointRounding.AwayFromZero))
                        {
                            int offset = ymin == current.YMax ? -1 : 1;
                            float adjacent = (ymin + offset - current.Y0) * current.Dx + current.X0;
                            if (ymin + offset >= other.YMin && ymin + offset <= other.YMax)
                            {
                                float adjacentOther = (ymin + offset - other.Y0) * other.Dx + other.X0;
                                if (xx[j - 1] > adjacent + 1 && xx[j - 1] > adjacentOther + 1)
                                    xx[j - 1] = MathF.Round(MathF.Max(adjacent, adjacentOther), MidpointRounding.AwayFromZero) + 1;
                                else if (xx[j - 1] < adjacent - 1 && xx[j - 1] < adjacentOther - 1)
                                    xx[j - 1] = MathF.Round(MathF.Min(adjacent, adjacentOther), MidpointRounding.AwayFromZero) - 1;
                                break;
                            }
                        }
                    }
                }
            }
            Array.Sort(xx, 0, j);
            for (int i = 1; i < j; i += 2)
            {
                int xStart = RoundUp(xx[i - 1]);
                int xEnd = RoundDown(xx[i]);
                if (xEnd < xStart) continue;
                HLine(image, width, height, xStart, ymin, xEnd, ink);
            }
        }
    }

    // ------------------------------------------------------------------ filters and geometry
    /// <summary>ImageFilter.MaxFilter(size): the image is expanded by size/2 with its edge pixels, then the maximum.</summary>
    public static byte[] MaxFilter(byte[] image, int width, int height, int size)
    {
        int r = size / 2;
        var output = new byte[image.Length];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            byte best = 0;
            for (int ky = -r; ky <= r; ky++)
            {
                int yy = Math.Clamp(y + ky, 0, height - 1);
                for (int kx = -r; kx <= r; kx++)
                {
                    byte value = image[yy * width + Math.Clamp(x + kx, 0, width - 1)];
                    if (value > best) best = value;
                }
            }
            output[y * width + x] = best;
        }
        return output;
    }

    /// <summary>Image.getbbox(): (left, top, right, bottom) of the non-zero pixels, right/bottom exclusive.</summary>
    public static (int Left, int Top, int Right, int Bottom)? GetBbox(byte[] image, int width, int height)
    {
        int left = width, top = height, right = -1, bottom = -1;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            if (image[y * width + x] == 0) continue;
            if (x < left) left = x;
            if (x > right) right = x;
            if (y < top) top = y;
            if (y > bottom) bottom = y;
        }
        return right < 0 ? null : (left, top, right + 1, bottom + 1);
    }

    public static byte[] Crop(byte[] image, int width, int left, int top, int right, int bottom)
    {
        int w = right - left, h = bottom - top;
        var output = new byte[w * h];
        for (int y = 0; y < h; y++) Array.Copy(image, (top + y) * width + left, output, y * w, w);
        return output;
    }

    public static void Paste(byte[] target, int targetWidth, int targetHeight, byte[] source, int width, int height, int x0, int y0)
    {
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int tx = x0 + x, ty = y0 + y;
            if ((uint)tx < (uint)targetWidth && (uint)ty < (uint)targetHeight) target[ty * targetWidth + tx] = source[y * width + x];
        }
    }

    // ------------------------------------------------------------------ Resample.c (8 bits per channel)
    public enum Filter { Bilinear, Bicubic }

    internal static byte[] ResizeOrdered(byte[] image, int width, int height, int targetWidth, int targetHeight, Filter filter, bool verticalFirst)
    {
        byte[] current = image;
        if (verticalFirst)
        {
            if (targetHeight != height) { current = Vertical(current, width, height, targetHeight, filter); height = targetHeight; }
            if (targetWidth != width) current = Horizontal(current, width, height, targetWidth, filter);
            return current;
        }
        if (targetWidth != width) { current = Horizontal(current, width, height, targetWidth, filter); width = targetWidth; }
        if (targetHeight != height) current = Vertical(current, width, height, targetHeight, filter);
        return current;
    }

    public static byte[] Resize(byte[] image, int width, int height, int targetWidth, int targetHeight, Filter filter)
    {
        if (width < 1 || height < 1 || targetWidth < 1 || targetHeight < 1 || image.Length != width * height)
            throw new ArgumentException("Invalid resize dimensions.");
        if (width == targetWidth && height == targetHeight) return (byte[])image.Clone();
        // Pillow 13 runs the vertical pass first exactly when the height shrinks by more than twice what the width
        // shrinks (always when the width grows). Found on 20,000 random sizes, BILINEAR and BICUBIC, no exception.
        bool verticalFirst = targetHeight < height && height - targetHeight > 2 * (width - targetWidth);
        return ResizeOrdered(image, width, height, targetWidth, targetHeight, filter, verticalFirst);
    }

    private static double Kernel(Filter filter, double x)
    {
        if (x < 0) x = -x;
        if (filter == Filter.Bilinear) return x < 1.0 ? 1.0 - x : 0.0;
        const double a = -0.5;
        if (x < 1.0) return ((a + 2.0) * x - (a + 3.0)) * x * x + 1;
        if (x < 2.0) return (((x - 5) * x + 8) * x - 4) * a;
        return 0.0;
    }

    private static (int[] Bounds, int[] Coeffs, int Ksize) Coefficients(int inSize, int outSize, Filter filter)
    {
        double support0 = filter == Filter.Bilinear ? 1.0 : 2.0;
        double scale = (double)inSize / outSize, filterScale = scale < 1.0 ? 1.0 : scale;
        double support = support0 * filterScale;
        int ksize = (int)Math.Ceiling(support) * 2 + 1;
        var bounds = new int[outSize * 2];
        var coeffs = new int[outSize * ksize];
        var k = new double[ksize];
        for (int xx = 0; xx < outSize; xx++)
        {
            double center = (xx + 0.5) * scale;
            double ww = 0.0, ss = 1.0 / filterScale;
            int xmin = (int)(center - support + 0.5);
            if (xmin < 0) xmin = 0;
            int xmax = (int)(center + support + 0.5);
            if (xmax > inSize) xmax = inSize;
            xmax -= xmin;
            for (int x = 0; x < xmax; x++)
            {
                double w = Kernel(filter, (x + xmin - center + 0.5) * ss);
                k[x] = w;
                ww += w;
            }
            for (int x = 0; x < xmax; x++)
            {
                double value = ww != 0.0 ? k[x] / ww : k[x];
                coeffs[xx * ksize + x] = value < 0 ? (int)(-0.5 + value * (1 << PrecisionBits)) : (int)(0.5 + value * (1 << PrecisionBits));
            }
            bounds[xx * 2] = xmin;
            bounds[xx * 2 + 1] = xmax;
        }
        return (bounds, coeffs, ksize);
    }

    private static byte Clip8(int value) =>
        value >= (1 << PrecisionBits << 8) ? (byte)255 : value <= 0 ? (byte)0 : (byte)(value >> PrecisionBits);

    private static byte[] Horizontal(byte[] input, int width, int height, int targetWidth, Filter filter)
    {
        var (bounds, coeffs, ksize) = Coefficients(width, targetWidth, filter);
        var output = new byte[targetWidth * height];
        for (int y = 0; y < height; y++)
        for (int xx = 0; xx < targetWidth; xx++)
        {
            int xmin = bounds[xx * 2], xmax = bounds[xx * 2 + 1];
            int ss = 1 << (PrecisionBits - 1);
            for (int x = 0; x < xmax; x++) ss += input[y * width + x + xmin] * coeffs[xx * ksize + x];
            output[y * targetWidth + xx] = Clip8(ss);
        }
        return output;
    }

    private static byte[] Vertical(byte[] input, int width, int height, int targetHeight, Filter filter)
    {
        var (bounds, coeffs, ksize) = Coefficients(height, targetHeight, filter);
        var output = new byte[width * targetHeight];
        for (int yy = 0; yy < targetHeight; yy++)
        {
            int ymin = bounds[yy * 2], ymax = bounds[yy * 2 + 1];
            for (int x = 0; x < width; x++)
            {
                int ss = 1 << (PrecisionBits - 1);
                for (int y = 0; y < ymax; y++) ss += input[(y + ymin) * width + x] * coeffs[yy * ksize + y];
                output[yy * width + x] = Clip8(ss);
            }
        }
        return output;
    }
}
