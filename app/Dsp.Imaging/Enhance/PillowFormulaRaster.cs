namespace DuplexScanPDF.Imaging.Enhance;

public sealed record FormulaRasterPoint(double X, double Y, double? Pressure = null);
public sealed record FormulaRasterInk(double X, double Y, double W, double H, int Angle, double StrokeWidth,
    string Brush, IReadOnlyList<FormulaRasterPoint> Points);
public sealed record FormulaRgbImage(int Width, int Height, byte[] Pixels);

/// <summary>The ink-only path of annotation_utils.render_object and formula_tools.ink_strokes_as_image.</summary>
public static class PillowFormulaRaster
{
    public static FormulaRgbImage Render(IReadOnlyList<FormulaRasterInk> strokes, int margin = 15)
    {
        const int pageWidth = 900, pageHeight = 1200;
        if (strokes.Count == 0) throw new ArgumentException("No ink strokes.", nameof(strokes));
        int left = Math.Max(0, strokes.Min(a => (int)((a.X - a.W / 2) * pageWidth)) - margin);
        int top = Math.Max(0, strokes.Min(a => (int)((a.Y - a.H / 2) * pageHeight)) - margin);
        int right = Math.Min(pageWidth, strokes.Max(a => (int)((a.X + a.W / 2) * pageWidth)) + margin);
        int bottom = Math.Min(pageHeight, strokes.Max(a => (int)((a.Y + a.H / 2) * pageHeight)) + margin);
        int width = right - left, height = bottom - top;
        if (width < 1 || height < 1) throw new ArgumentException("Empty ink crop.", nameof(strokes));
        byte[] gray = new byte[checked(width * height)];
        Array.Fill(gray, (byte)255);
        foreach (var stroke in strokes)
        {
            int w = Math.Max(6, (int)(stroke.W * pageWidth));
            int h = Math.Max(6, (int)(stroke.H * pageHeight));
            if (Math.Max(w, h) > 2000)
            {
                double scale = 2000.0 / Math.Max(w, h);
                w = Math.Max(6, (int)(w * scale));
                h = Math.Max(6, (int)(h * scale));
            }
            int sw = Math.Max(1, (int)Math.Round(stroke.StrokeWidth * pageWidth / 650.0));
            bool smooth = (long)w * h <= 550_000 && Math.Max(w, h) <= 1600;
            int scaleFactor = smooth ? 2 : 1;
            int layerWidth = w * scaleFactor, layerHeight = h * scaleFactor;
            byte[] alpha = Draw(stroke, layerWidth, layerHeight, sw * scaleFactor);
            if (smooth) alpha = ResizeAlpha(alpha, layerWidth, layerHeight, w, h);
            if (stroke.Angle != 0)
            {
                (alpha, w, h) = RotateAlpha(alpha, w, h, stroke.Angle);
            }
            int ox = (int)Math.Round(stroke.X * pageWidth - w / 2.0) - left;
            int oy = (int)Math.Round(stroke.Y * pageHeight - h / 2.0) - top;
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int dx = ox + x, dy = oy + y;
                if ((uint)dx >= (uint)width || (uint)dy >= (uint)height) continue;
                int i = dy * width + dx;
                gray[i] = (byte)((gray[i] * (255 - alpha[y * w + x]) + 127) / 255);
            }
        }
        byte[] rgb = new byte[checked(width * height * 3)];
        for (int i = 0; i < gray.Length; i++) rgb[i * 3] = rgb[i * 3 + 1] = rgb[i * 3 + 2] = gray[i];
        return new FormulaRgbImage(width, height, rgb);
    }

    internal static byte[] Draw(FormulaRasterInk stroke, int width, int height, int sw)
    {
        var alpha = new byte[checked(width * height)];
        byte color = stroke.Brush == "pencil" ? (byte)210 : (byte)255;
        int thick = Math.Max(1, sw);
        var pts = stroke.Points.Select(p => ((int)(p.X * (width - 1)), (int)(p.Y * (height - 1)))).ToArray();
        if (pts.Length == 0) pts = [(width / 2, height / 2)];
        if (pts.Length == 1)
        {
            Circle(alpha, width, height, pts[0].Item1, pts[0].Item2, thick, color);
            return alpha;
        }
        bool pressure = stroke.Brush is "pen" or "pencil" && stroke.Points.Any(p => p.Pressure is not null);
        for (int i = 0; i < pts.Length - 1; i++)
        {
            int diameter = thick;
            if (pressure)
            {
                double a = Math.Clamp(stroke.Points[i].Pressure ?? 1, .45, 1.25);
                double b = Math.Clamp(stroke.Points[i + 1].Pressure ?? 1, .45, 1.25);
                diameter = Math.Max(1, (int)Math.Round(thick * (a + b) / 2));
            }
            Line(alpha, width, height, pts[i], pts[i + 1], diameter, color);
            if (pressure)
            {
                Circle(alpha, width, height, pts[i].Item1, pts[i].Item2, diameter, color);
                Circle(alpha, width, height, pts[i + 1].Item1, pts[i + 1].Item2, diameter, color);
            }
        }
        if (!pressure && thick > 4)
            for (int i = 1; i < pts.Length - 1; i++) Joint(alpha, width, height, pts[i - 1], pts[i], pts[i + 1], thick, color);
        if (!pressure && stroke.Brush is "pen" or "highlighter")
        {
            Circle(alpha, width, height, pts[0].Item1, pts[0].Item2, thick, color);
            Circle(alpha, width, height, pts[^1].Item1, pts[^1].Item2, thick, color);
        }
        return alpha;
    }

    private static void Joint(byte[] alpha, int width, int height, (int X, int Y) before,
        (int X, int Y) point, (int X, int Y) after, int thick, byte color)
    {
        static double Direction((int X, int Y) a, (int X, int Y) b) =>
            (Math.Atan2(b.X - a.X, a.Y - b.Y) * 180 / Math.PI + 360) % 360;
        double incoming = Direction(before, point), outgoing = Direction(point, after);
        if (incoming == outgoing) return;
        bool flipped = (outgoing > incoming && outgoing - 180 > incoming)
            || (outgoing < incoming && outgoing + 180 > incoming);
        double start = flipped ? outgoing : incoming - 180;
        double end = flipped ? incoming : outgoing - 180;
        start = (start + 360) % 360;
        end = (end + 360) % 360;
        int left = (int)(point.X - thick / 2.0 + 1), right = (int)(point.X + thick / 2.0 - 1);
        int top = (int)(point.Y - thick / 2.0 + 1), bottom = (int)(point.Y + thick / 2.0 - 1);
        double cx = (left + right) / 2.0, cy = (top + bottom) / 2.0;
        int size = right - left + 1;
        for (int y = Math.Max(0, top); y <= Math.Min(height - 1, bottom); y++)
        for (int x = Math.Max(0, left); x <= Math.Min(width - 1, right); x++)
        {
            int edge = PillowFormulaEllipseMasks.Left(size, y - top);
            if (edge == 255 || x < left + edge || x > right - edge) continue;
            double angle = (Math.Atan2(y - cy, x - cx) * 180 / Math.PI + 360) % 360;
            if (start <= end ? angle >= start && angle <= end : angle >= start || angle <= end)
                alpha[y * width + x] = color;
        }
        // Pillow includes the two radial boundaries of a pieslice in addition
        // to its angular interior. This matters for small curve joints.
        (int X, int Y) RadiusEnd(double angle)
        {
            double radians = angle * Math.PI / 180;
            double radius = (size - 1) / 2.0;
            return ((int)Math.Round(cx + radius * Math.Cos(radians)),
                (int)Math.Round(cy + radius * Math.Sin(radians)));
        }
        Line(alpha, width, height, ((int)cx, (int)cy), RadiusEnd(start), 1, color);
        Line(alpha, width, height, ((int)cx, (int)cy), RadiusEnd(end), 1, color);
        if (thick > 8)
        {
            (int X, int Y) At(double angle)
            {
                double rad = (angle - 90) * Math.PI / 180;
                double dist = thick / 2.0 - 1;
                double dx = dist * Math.Cos(rad), dy = dist * Math.Sin(rad);
                return (point.X + (int)(dx > 0 ? Math.Floor(dx) : Math.Ceiling(dx)),
                    point.Y + (int)(dy > 0 ? Math.Floor(dy) : Math.Ceiling(dy)));
            }
            var one = At(incoming + (flipped ? 90 : -90));
            var two = At(outgoing + (flipped ? 90 : -90));
            Line(alpha, width, height, one, point, 3, color);
            Line(alpha, width, height, point, two, 3, color);
        }
    }

    private static void Circle(byte[] alpha, int width, int height, int cx, int cy, int diameter, byte color)
    {
        int left = (int)(cx - diameter / 2.0), right = (int)(cx + diameter / 2.0);
        int top = (int)(cy - diameter / 2.0), bottom = (int)(cy + diameter / 2.0);
        int size = right - left + 1;
        for (int y = Math.Max(0, top); y <= Math.Min(height - 1, bottom); y++)
        {
            int start = PillowFormulaEllipseMasks.Left(size, y - top);
            if (start == 255) continue;
            for (int x = Math.Max(0, left + start); x <= Math.Min(width - 1, right - start); x++)
                alpha[y * width + x] = color;
        }
    }

    private static void Line(byte[] alpha, int width, int height, (int X, int Y) a, (int X, int Y) b, int diameter, byte color)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double length = double.Hypot(dx, dy);
        if (length == 0)
        {
            if ((uint)a.X < (uint)width && (uint)a.Y < (uint)height) alpha[a.Y * width + a.X] = color;
            return;
        }
        int positive = diameter / 2, negative = (diameter - 1) / 2;
        static int Nearest(double value) => (int)Math.Floor(value + .5);
        int px = Math.Sign(dy) * Nearest(Math.Abs(dy) * positive / length);
        int nx = -Math.Sign(dy) * Nearest(Math.Abs(dy) * negative / length);
        int py = -Math.Sign(dx) * Nearest(Math.Abs(dx) * negative / length);
        int ny = Math.Sign(dx) * Nearest(Math.Abs(dx) * positive / length);
        (int X, int Y)[] polygon =
        [
            (a.X + px, a.Y + py), (b.X + px, b.Y + py),
            (b.X + nx, b.Y + ny), (a.X + nx, a.Y + ny),
        ];
        int top = Math.Max(0, polygon.Min(p => p.Y));
        int bottom = Math.Min(height - 1, polygon.Max(p => p.Y));
        Span<double> crossings = stackalloc double[8];
        for (int y = top; y <= bottom; y++)
        {
            int count = 0;
            for (int edge = 0; edge < 4; edge++)
            {
                var p = polygon[edge];
                var q = polygon[(edge + 1) % 4];
                if (p.Y == q.Y || y < Math.Min(p.Y, q.Y) || y > Math.Max(p.Y, q.Y)) continue;
                crossings[count++] = p.X + (y - p.Y) * (q.X - p.X) / (double)(q.Y - p.Y);
            }
            if (count < 2) continue;
            double min = crossings[0], max = crossings[0];
            for (int i = 1; i < count; i++) { min = Math.Min(min, crossings[i]); max = Math.Max(max, crossings[i]); }
            int left = Math.Max(0, (int)Math.Floor(min + .5));
            int right = Math.Min(width - 1, (int)Math.Ceiling(max - .5));
            for (int x = left; x <= right; x++) alpha[y * width + x] = color;
        }
    }

    internal static byte[] ResizeAlpha(byte[] alpha, int width, int height, int targetWidth, int targetHeight)
    {
        var triple = new byte[checked(alpha.Length * 3)];
        for (int i = 0; i < alpha.Length; i++) triple[i * 3] = triple[i * 3 + 1] = triple[i * 3 + 2] = alpha[i];
        // Pillow's RGBA 2x reduction runs the vertical pass first for tall inputs.
        // Its tie boundary is height == 2 * width; otherwise horizontal runs first.
        byte[] resized;
        if (height > 2 * width)
        {
            byte[] vertical = PillowEnhanceRgb.Resize(triple, width, height, width, targetHeight);
            resized = PillowEnhanceRgb.Resize(vertical, width, targetHeight, targetWidth, targetHeight);
        }
        else resized = PillowEnhanceRgb.Resize(triple, width, height, targetWidth, targetHeight);
        var output = new byte[targetWidth * targetHeight];
        for (int i = 0; i < output.Length; i++) output[i] = resized[i * 3];
        return output;
    }

    private static (byte[] Pixels, int Width, int Height) RotateAlpha(byte[] source, int width, int height, int clockwise)
    {
        double radians = clockwise * Math.PI / 180;
        double a = Math.Round(Math.Cos(radians), 15), b = Math.Round(Math.Sin(radians), 15);
        double d = -b, e = a;
        double c = -a * width / 2.0 - b * height / 2.0 + width / 2.0;
        double f = -d * width / 2.0 - e * height / 2.0 + height / 2.0;
        double[] cornersX = [c, a * width + c, a * width + b * height + c, b * height + c];
        double[] cornersY = [f, d * width + f, d * width + e * height + f, e * height + f];
        int outputWidth = (int)Math.Ceiling(cornersX.Max()) - (int)Math.Floor(cornersX.Min());
        int outputHeight = (int)Math.Ceiling(cornersY.Max()) - (int)Math.Floor(cornersY.Min());
        c += a * -(outputWidth - width) / 2.0 + b * -(outputHeight - height) / 2.0;
        f += d * -(outputWidth - width) / 2.0 + e * -(outputHeight - height) / 2.0;
        byte[] output = new byte[checked(outputWidth * outputHeight)];
        for (int y = 0; y < outputHeight; y++)
        for (int x = 0; x < outputWidth; x++)
        {
            double sx = a * (x + .5) + b * (y + .5) + c - .5;
            double sy = d * (x + .5) + e * (y + .5) + f - .5;
            int ix = (int)Math.Floor(sx), iy = (int)Math.Floor(sy);
            double sum = 0;
            for (int ky = -1; ky <= 2; ky++)
            for (int kx = -1; kx <= 2; kx++)
            {
                int px = ix + kx, py = iy + ky;
                if ((uint)px >= (uint)width || (uint)py >= (uint)height) continue;
                sum += source[py * width + px] * Cubic(sx - px) * Cubic(sy - py);
            }
            output[y * outputWidth + x] = (byte)Math.Clamp((int)sum, 0, 255);
        }
        return (output, outputWidth, outputHeight);
    }

    private static double Cubic(double x)
    {
        x = Math.Abs(x);
        if (x < 1) return 1 + x * x * (-2 + x);
        if (x < 2) return 4 + x * (-8 + x * (5 - x));
        return 0;
    }
}
