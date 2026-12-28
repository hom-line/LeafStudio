namespace DuplexScanPDF.Imaging;

/// <summary>Synthetic test photos with known answers (S4_8A_RESTORE_SPEC 7.1): documents with text lines and nine
/// markers, placed in 3-D (in-plane turn up to 30 deg, tilt up to 25 deg) and seen through a pinhole camera, on a
/// plain, striped or noisy table, with a soft shadow and sensor noise. Deterministic for a given seed. Tests only.</summary>
internal static class Synthetic
{
    internal enum Table { Plain, Stripes, Noise, LowContrast }

    /// <param name="Frame">Draws a ruled box around part of the text (like an article frame on an exam page).</param>
    internal sealed record Page(double Width, double Height, byte R, byte G, byte B, int Seed, bool Frame = false)
    {
        /// <summary>The nine marker centres, in page units.</summary>
        public Pt[] Markers => [.. from fy in new[] { 0.2, 0.5, 0.8 } from fx in new[] { 0.2, 0.5, 0.8 } select new Pt(fx * Width, fy * Height)];

        /// <summary>0 = ink, 1 = paper, at page point (u, v).</summary>
        public double Paper(double u, double v)
        {
            double r = 0.015 * Width;
            foreach (var m in Markers)
                if ((u - m.X) * (u - m.X) + (v - m.Y) * (v - m.Y) <= r * r) return 0;
            if (Frame)
            {
                double t = 0.006 * Width, fx0 = 0.12 * Width, fx1 = 0.88 * Width, fy0 = 0.22 * Height, fy1 = 0.58 * Height;
                bool inX = u >= fx0 - t && u <= fx1 + t, inY = v >= fy0 - t && v <= fy1 + t;
                if (inX && inY && (Math.Abs(u - fx0) <= t || Math.Abs(u - fx1) <= t || Math.Abs(v - fy0) <= t || Math.Abs(v - fy1) <= t)) return 0;
            }
            double mx = 0.08 * Width, my = 0.08 * Height;
            if (u < mx || u > Width - mx || v < my || v > Height - my) return 1;
            double pitch = 0.035 * Height, line = 0.013 * Height;
            int row = (int)((v - my) / pitch);
            if ((v - my) - row * pitch > line) return 1;
            double len = 0.45 + 0.5 * Hash01(Seed, row);
            if ((u - mx) / (Width - 2 * mx) > len) return 1;
            // Words: gaps every so often.
            int word = (int)((u - mx) / (0.07 * Width));
            return Hash01(Seed * 31 + row, word) < 0.18 ? 1 : 0;
        }
    }

    internal sealed record Doc(Page Page, Quad Corners, Homography PageToImage);

    internal sealed record Scene(RgbaImage Image, Doc[] Docs, Table Table, int Seed);

    internal static double Hash01(int a, int b)
    {
        unchecked
        {
            uint h = (uint)(a * 73856093) ^ (uint)(b * 19349663) ^ 0x9E3779B9u;
            h ^= h >> 16; h *= 0x7feb352d; h ^= h >> 15; h *= 0x846ca68b; h ^= h >> 16;
            return (h & 0xFFFFFF) / (double)0x1000000;
        }
    }

    /// <summary>Scene number <paramref name="seed"/> of the test set: 1-3 documents; every eighth one is a white page on
    /// a light grey table.</summary>
    internal static Scene Make(int seed, int width = 1600, int height = 1200)
    {
        var rnd = new Random(seed);
        var table = seed % 8 == 7 ? Table.LowContrast : (Table)(seed % 3);
        int count = 1 + seed % 3;
        double f = 1.2 * width;
        var docs = new List<Doc>();
        for (int attempt = 0; docs.Count < count && attempt < 400; attempt++)
        {
            double scale = count == 1 ? 0.62 : count == 2 ? 0.5 : 0.4;
            double aspect = rnd.NextDouble() < 0.7 ? 1.414 : 0.4 + rnd.NextDouble() * 0.5;   // A-paper or ticket / card
            if (rnd.NextDouble() < 0.5) aspect = 1 / aspect;
            double ph = height * scale * (aspect >= 1 ? 1 : aspect * 0.9 + 0.2), pw = ph / aspect;
            if (pw > width * scale) { pw = width * scale; ph = pw * aspect; }
            byte pr = 246, pg = 245, pb = 240;
            if (table != Table.LowContrast && rnd.NextDouble() < 0.25) { pr = 244; pg = 222; pb = 190; }   // tinted ticket
            var page = new Page(pw, ph, pr, pg, pb, seed * 10 + docs.Count);
            double rz = (rnd.NextDouble() * 2 - 1) * 30 * Math.PI / 180;
            double tilt = rnd.NextDouble() * 25 * Math.PI / 180, dir = rnd.NextDouble() * 2 * Math.PI;
            double tx = tilt * Math.Cos(dir), ty = tilt * Math.Sin(dir);
            double z = f;   // page units ~ pixels at the centre
            var centre = new Pt(width * (0.2 + 0.6 * rnd.NextDouble()), height * (0.2 + 0.6 * rnd.NextDouble()));
            var corners = new Pt[4];
            Pt Project(double u, double v)
            {
                double x = u - pw / 2, y = v - ph / 2;
                double x1 = x * Math.Cos(rz) - y * Math.Sin(rz), y1 = x * Math.Sin(rz) + y * Math.Cos(rz), z1 = 0;
                double y2 = y1 * Math.Cos(tx) - z1 * Math.Sin(tx), z2 = y1 * Math.Sin(tx) + z1 * Math.Cos(tx);
                double x3 = x1 * Math.Cos(ty) + z2 * Math.Sin(ty), z3 = -x1 * Math.Sin(ty) + z2 * Math.Cos(ty);
                double X = x3 + (centre.X - width / 2.0), Y = y2 + (centre.Y - height / 2.0), Z = z + z3;
                return new(f * X / Z + width / 2.0, f * Y / Z + height / 2.0);
            }
            corners[0] = Project(0, 0); corners[1] = Project(pw, 0); corners[2] = Project(pw, ph); corners[3] = Project(0, ph);
            var quad = new Quad(corners[0], corners[1], corners[2], corners[3]);
            double margin = 24;
            if (corners.Any(c => c.X < margin || c.Y < margin || c.X > width - margin || c.Y > height - margin)) continue;
            if (docs.Any(d => Overlaps(d.Corners, quad, 30))) continue;
            var h = Homography.Map([new(0, 0), new(pw, 0), new(pw, ph), new(0, ph)], corners);
            docs.Add(new(page, quad, h));
        }
        var img = DrawTable(table, width, height, rnd);
        foreach (var d in docs) DrawDoc(img, d);
        Shade(img, rnd, table == Table.LowContrast ? 0.25 : 0.4);
        AddNoise(img, rnd, 4);
        return new(img, [.. docs], table, seed);
    }

    /// <summary>A close-up: one framed page so near the camera that one whole side is outside the photo (side = seed
    /// mod 4: left, right, top, bottom). The answer is the visible part, a four-corner outline with two corners on the
    /// photo's border.</summary>
    internal static Scene MakeCloseUp(int seed, int width = 1200, int height = 1600)
    {
        var rnd = new Random(1000 + seed);
        var table = seed % 4 == 3 ? Table.LowContrast : (Table)(seed % 3);
        int side = seed % 4;
        double f = 1.2 * width;
        for (int attempt = 0; attempt < 2000; attempt++)
        {
            double ph = height * (0.62 + 0.12 * rnd.NextDouble()), pw = ph / 1.414;
            double rz = (rnd.NextDouble() * 2 - 1) * 8 * Math.PI / 180;
            double tilt = rnd.NextDouble() * 15 * Math.PI / 180, dir = rnd.NextDouble() * 2 * Math.PI;
            double tx = tilt * Math.Cos(dir), ty = tilt * Math.Sin(dir);
            double out_ = 0.08 + 0.15 * rnd.NextDouble();
            var centre = side switch
            {
                0 => new Pt(pw / 2 - out_ * pw, height / 2.0 + (rnd.NextDouble() - 0.5) * 0.2 * height),
                1 => new Pt(width - pw / 2 + out_ * pw, height / 2.0 + (rnd.NextDouble() - 0.5) * 0.2 * height),
                2 => new Pt(width / 2.0 + (rnd.NextDouble() - 0.5) * 0.1 * width, ph / 2 - out_ * ph),
                _ => new Pt(width / 2.0 + (rnd.NextDouble() - 0.5) * 0.1 * width, height - ph / 2 + out_ * ph),
            };
            Pt Project(double u, double v)
            {
                double x = u - pw / 2, y = v - ph / 2;
                double x1 = x * Math.Cos(rz) - y * Math.Sin(rz), y1 = x * Math.Sin(rz) + y * Math.Cos(rz);
                double y2 = y1 * Math.Cos(tx), z2 = y1 * Math.Sin(tx);
                double x3 = x1 * Math.Cos(ty) + z2 * Math.Sin(ty), z3 = -x1 * Math.Sin(ty) + z2 * Math.Cos(ty);
                double X = x3 + (centre.X - width / 2.0), Y = y2 + (centre.Y - height / 2.0), Z = f + z3;
                return new(f * X / Z + width / 2.0, f * Y / Z + height / 2.0);
            }
            var c = new[] { Project(0, 0), Project(pw, 0), Project(pw, ph), Project(0, ph) };
            var full = new Quad(c[0], c[1], c[2], c[3]);
            var visible = Clip(c, width, height);
            if (visible.Count != 4) continue;
            int onBorder = visible.Count(p => p.X < 0.01 || p.Y < 0.01 || p.X > width - 0.01 || p.Y > height - 0.01);
            int inside = visible.Count(p => p.X > 30 && p.Y > 30 && p.X < width - 30 && p.Y < height - 30);
            if (onBorder != 2 || inside != 2) continue;
            var page = new Page(pw, ph, 246, 245, 240, 5000 + seed, Frame: true);
            var h = Homography.Map([new(0, 0), new(pw, 0), new(pw, ph), new(0, ph)], c);
            var img = DrawTable(table, width, height, rnd);
            DrawDoc(img, new Doc(page, full, h));
            Shade(img, rnd, table == Table.LowContrast ? 0.25 : 0.4);
            AddNoise(img, rnd, 4);
            return new(img, [new Doc(page, Quad.Ordered(visible), h)], table, seed);
        }
        throw new InvalidOperationException("no close-up layout for seed " + seed);
    }

    /// <summary>The part of a convex polygon inside [0,w] x [0,h] (Sutherland-Hodgman).</summary>
    internal static List<Pt> Clip(IReadOnlyList<Pt> poly, double w, double h)
    {
        var pts = poly.ToList();
        foreach (var (inside, cross) in new (Func<Pt, bool>, Func<Pt, Pt, Pt>)[]
        {
            (p => p.X >= 0, (a, b) => a + (b - a) * ((0 - a.X) / (b.X - a.X))),
            (p => p.X <= w, (a, b) => a + (b - a) * ((w - a.X) / (b.X - a.X))),
            (p => p.Y >= 0, (a, b) => a + (b - a) * ((0 - a.Y) / (b.Y - a.Y))),
            (p => p.Y <= h, (a, b) => a + (b - a) * ((h - a.Y) / (b.Y - a.Y))),
        })
        {
            var o = new List<Pt>();
            for (int i = 0; i < pts.Count; i++)
            {
                Pt a = pts[i], b = pts[(i + 1) % pts.Count];
                bool ia = inside(a), ib = inside(b);
                if (ia) o.Add(a);
                if (ia != ib) o.Add(cross(a, b));
            }
            pts = o;
            if (pts.Count == 0) break;
        }
        return pts;
    }

    private static bool Overlaps(Quad a, Quad b, double gap)
    {
        static (double, double, double, double) Box(Quad q) =>
            (q.Corners.Min(c => c.X), q.Corners.Min(c => c.Y), q.Corners.Max(c => c.X), q.Corners.Max(c => c.Y));
        var (ax0, ay0, ax1, ay1) = Box(a);
        var (bx0, by0, bx1, by1) = Box(b);
        return ax0 - gap < bx1 && bx0 - gap < ax1 && ay0 - gap < by1 && by0 - gap < ay1;
    }

    private static RgbaImage DrawTable(Table t, int w, int h, Random rnd)
    {
        var img = new RgbaImage(w, h);
        var d = img.Data;
        int baseR, baseG, baseB;
        switch (t)
        {
            case Table.LowContrast: baseR = baseG = baseB = 196 + rnd.Next(10); break;
            case Table.Stripes: baseR = 120 + rnd.Next(30); baseG = 80 + rnd.Next(20); baseB = 50 + rnd.Next(15); break;
            case Table.Noise: baseR = baseG = baseB = 70 + rnd.Next(60); break;
            default: baseR = 40 + rnd.Next(120); baseG = 40 + rnd.Next(100); baseB = 40 + rnd.Next(100); break;
        }
        double period = 7 + rnd.NextDouble() * 6, angle = rnd.NextDouble() * Math.PI;
        int noiseSeed = rnd.Next();
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            double v = 0;
            if (t == Table.Stripes) v = 14 * Math.Sin((x * Math.Cos(angle) + y * Math.Sin(angle)) * 2 * Math.PI / period) + 8 * (Hash01(noiseSeed + y, x / 3) - 0.5);
            else if (t == Table.Noise) v = 40 * (Hash01(noiseSeed + y, x) - 0.5);
            int i = (y * w + x) * 4;
            d[i] = Clamp(baseR + v); d[i + 1] = Clamp(baseG + v); d[i + 2] = Clamp(baseB + v); d[i + 3] = 255;
        }
        return img;
    }

    private static void DrawDoc(RgbaImage img, Doc doc)
    {
        var inv = Homography.Map(doc.Corners.Corners, [new(0, 0), new(doc.Page.Width, 0), new(doc.Page.Width, doc.Page.Height), new(0, doc.Page.Height)]);
        var c = doc.Corners.Corners;
        int x0 = Math.Max(0, (int)c.Min(p => p.X) - 1), x1 = Math.Min(img.Width - 1, (int)c.Max(p => p.X) + 1);
        int y0 = Math.Max(0, (int)c.Min(p => p.Y) - 1), y1 = Math.Min(img.Height - 1, (int)c.Max(p => p.Y) + 1);
        var d = img.Data;
        var page = doc.Page;
        Parallel.For(y0, y1 + 1, y =>
        {
            for (int x = x0; x <= x1; x++)
            {
                double cover = 0, paper = 0;
                for (int sy = 0; sy < 3; sy++)
                for (int sx = 0; sx < 3; sx++)
                {
                    var p = new Pt(x + (sx + 0.5) / 3, y + (sy + 0.5) / 3);
                    if (!doc.Corners.Contains(p)) continue;
                    var uv = inv.Apply(p);
                    cover += 1;
                    paper += page.Paper(uv.X, uv.Y);
                }
                if (cover == 0) continue;
                double a = cover / 9, k = paper / cover;
                int i = (y * img.Width + x) * 4;
                double r = 30 + (page.R - 30) * k, g = 30 + (page.G - 30) * k, b = 35 + (page.B - 35) * k;
                d[i] = Clamp(d[i] * (1 - a) + r * a); d[i + 1] = Clamp(d[i + 1] * (1 - a) + g * a); d[i + 2] = Clamp(d[i + 2] * (1 - a) + b * a);
            }
        });
    }

    /// <summary>Multiplies the image by a soft shadow: up to <paramref name="depth"/> darker towards one side.</summary>
    internal static void Shade(RgbaImage img, Random rnd, double depth)
    {
        double angle = rnd.NextDouble() * 2 * Math.PI, ca = Math.Cos(angle), sa = Math.Sin(angle);
        double half = Math.Sqrt(img.Width * img.Width + img.Height * img.Height) / 2;
        var d = img.Data;
        for (int y = 0; y < img.Height; y++)
        for (int x = 0; x < img.Width; x++)
        {
            double t = ((x - img.Width / 2.0) * ca + (y - img.Height / 2.0) * sa) / half;   // -1..1
            double s = Math.Clamp((t + 0.2) / 1.0, 0, 1);
            double k = 1 - depth * s * s * (3 - 2 * s);
            int i = (y * img.Width + x) * 4;
            d[i] = Clamp(d[i] * k); d[i + 1] = Clamp(d[i + 1] * k); d[i + 2] = Clamp(d[i + 2] * k);
        }
    }

    private static void AddNoise(RgbaImage img, Random rnd, int amount)
    {
        var d = img.Data;
        for (int i = 0; i < d.Length; i += 4)
        {
            int n = rnd.Next(-amount, amount + 1);
            d[i] = Clamp(d[i] + n); d[i + 1] = Clamp(d[i + 1] + n); d[i + 2] = Clamp(d[i + 2] + n);
        }
    }

    /// <summary>A flat page image (what a perfect scan would give) and its paper mask (true = paper).</summary>
    internal static (RgbaImage Image, bool[] PaperMask) Flat(Page page)
    {
        int w = (int)page.Width, h = (int)page.Height;
        var img = new RgbaImage(w, h);
        var mask = new bool[w * h];
        var d = img.Data;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            double k = page.Paper(x + 0.5, y + 0.5);
            int i = (y * w + x) * 4;
            d[i] = Clamp(30 + (page.R - 30) * k); d[i + 1] = Clamp(30 + (page.G - 30) * k); d[i + 2] = Clamp(35 + (page.B - 35) * k); d[i + 3] = 255;
            mask[y * w + x] = k >= 1;
        }
        return (img, mask);
    }

    private static byte Clamp(double v) => (byte)Math.Clamp((int)Math.Round(v), 0, 255);
}
