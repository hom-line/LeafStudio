namespace DuplexScanPDF.Imaging;

public enum LightMode { Auto, Enhance, Original, Gray, BlackWhite, Clear }

/// <summary>Lighting repair (S4_8A_RESTORE_SPEC 4.3) for a rectified document: estimates the paper's brightness
/// everywhere (shadows, uneven light, colour cast), divides it out so the paper becomes even white, then stretches
/// the contrast. Ink stays as dark relative to the paper as before or darker.</summary>
public static class Lighting
{
    public const double PaperWhite = 250;
    public const int DefaultClearStrength = 60;

    public static RgbaImage Repair(RgbaImage src, LightMode mode, CancellationToken cancel = default,
        int clearStrength = DefaultClearStrength)
    {
        if (mode == LightMode.Original) return src.Clone();
        if (mode == LightMode.Clear) return Clear(src, Math.Clamp(clearStrength, 0, 100), cancel);
        var flat = Flatten(src, cancel);
        Stretch(flat, mode == LightMode.Enhance ? 1.6 : 1.0);
        if (mode is LightMode.Gray or LightMode.BlackWhite) ToGray(flat, mode == LightMode.BlackWhite);
        return flat;
    }

    private static RgbaImage Clear(RgbaImage src, int strength, CancellationToken cancel)
    {
        if (strength == 0) return src.Clone();
        var (w, h, pixels) = (src.Width, src.Height, src.Data);
        int block = Math.Max(8, Math.Max(w, h) / 32);
        int bw = (w + block - 1) / block, bh = (h + block - 1) / block;
        var paper = new float[bw * bh];
        var paperRed = new float[paper.Length];
        var paperBlue = new float[paper.Length];
        var options = new ParallelOptions { CancellationToken = cancel };
        Parallel.For(0, bh, options, by =>
        {
            for (int bx = 0; bx < bw; bx++)
            {
                float light = 0;
                int sample = (by * block * w + bx * block) * 4;
                int endY = Math.Min(h, (by + 1) * block), endX = Math.Min(w, (bx + 1) * block);
                for (int y = by * block; y < endY; y++)
                for (int x = bx * block; x < endX; x++)
                {
                    int i = (y * w + x) * 4;
                    float value = Luma(i);
                    if (value <= light) continue;
                    light = value;
                    sample = i;
                }
                int blockIndex = by * bw + bx;
                paper[blockIndex] = light;
                if (light >= 32)
                {
                    paperRed[blockIndex] = (pixels[sample] - light) / light;
                    paperBlue[blockIndex] = (pixels[sample + 2] - light) / light;
                }
            }
        });
        var lit = (float[])paper.Clone();
        Array.Sort(lit);
        float litThreshold = lit[lit.Length / 2];
        double redCast = MedianCast(paperRed), blueCast = MedianCast(paperBlue);
        double greenCast = -(0.299 * redCast + 0.114 * blueCast) / 0.587;
        paper = Box(Box(MaxFilter(paper, bw, bh), bw, bh), bw, bh);
        var columns = new (int Left, int Right, double Blend)[w];
        for (int x = 0; x < w; x++)
        {
            double fx = Math.Clamp((x + 0.5) / block - 0.5, 0, bw - 1);
            int left = (int)fx;
            columns[x] = (left, Math.Min(bw - 1, left + 1), fx - left);
        }
        var result = new RgbaImage(w, h);
        double mix = Math.Min(1, strength / (double)DefaultClearStrength);
        double gamma = 1.8 + 0.5 * Math.Max(0, strength - DefaultClearStrength) / 40;
        Parallel.For(0, h, options, y =>
        {
            double fy = Math.Clamp((y + 0.5) / block - 0.5, 0, bh - 1);
            int y0 = (int)fy, y1 = Math.Min(bh - 1, y0 + 1);
            for (int x = 0; x < w; x++)
            {
                var (x0, x1, blend) = columns[x];
                double upper = Lerp(paper[y0 * bw + x0], paper[y0 * bw + x1], blend);
                double lower = Lerp(paper[y1 * bw + x0], paper[y1 * bw + x1], blend);
                double background = Lerp(upper, lower, fy - y0);
                int i = (y * w + x) * 4;
                double luma = Luma(i);
                int max = Math.Max(pixels[i], Math.Max(pixels[i + 1], pixels[i + 2]));
                int min = Math.Min(pixels[i], Math.Min(pixels[i + 1], pixels[i + 2]));
                double saturation = max == 0 ? 0 : (double)(max - min) / max;
                double color = Math.Clamp((saturation - 0.08) / 0.5, 0, 1);
                double ratio = luma / Math.Max(background, 8);
                double t = Math.Clamp((ratio - 0.35) / (0.93 - 0.35), 0, 1);
                double exponent = Lerp(gamma, 1, color);
                double mapped = t is 0 or 1 ? 255 * t : 255 * Math.Pow(t, exponent);
                // Protect chroma from both paper whitening and the black end of the ink curve.
                double target = Lerp(luma, Lerp(mapped, luma * 0.9, color), mix);
                if (t > 0 && t < 1 && saturation < 0.28 && x > 0 && x < w - 1 && y > 0 && y < h - 1)
                {
                    int stride = w * 4;
                    double a = Luma(i - 4), b = Luma(i + 4), c = Luma(i - stride), d = Luma(i + stride);
                    double detail = luma - (a + b + c + d) * 0.25;
                    double lo = Math.Min(luma, Math.Min(Math.Min(a, b), Math.Min(c, d)));
                    double hi = Math.Max(luma, Math.Max(Math.Max(a, b), Math.Max(c, d)));
                    // Limit the correction to the local luminance range, with at most four source levels of overshoot.
                    double sharpened = Math.Clamp(luma + 2.1 * detail, lo - 4, hi + 4);
                    double sharpT = Math.Clamp((sharpened / Math.Max(background, 8) - 0.35) / 0.58, 0, 1);
                    double sharpMapped = sharpT is 0 or 1 ? 255 * sharpT : 255 * Math.Pow(sharpT, exponent);
                    target = Math.Clamp(target + Math.Clamp(sharpMapped - mapped, -18, 12) * mix * (1 - color), 0, 255);
                }
                if (target is 0 or 255)
                {
                    result.Data[i] = result.Data[i + 1] = result.Data[i + 2] = (byte)target;
                    result.Data[i + 3] = pixels[i + 3];
                    continue;
                }
                double chroma = target / Math.Max(luma, 1) * (1 + 0.18 * color * mix)
                    * Lerp(1 - mix, 1, Math.Max(color, 1 - t));
                double correction = luma * mix * (1 - Math.Clamp((saturation - 0.10) / 0.15, 0, 1));
                double red = pixels[i] - luma - correction * redCast;
                double green = pixels[i + 1] - luma - correction * greenCast;
                double blue = pixels[i + 2] - luma - correction * blueCast;
                // Uniform chroma scaling keeps hue even when one channel would otherwise clip.
                double high = Math.Max(red, Math.Max(green, blue)), low = Math.Min(red, Math.Min(green, blue));
                if (high > 0) chroma = Math.Min(chroma, (255 - target) / high);
                if (low < 0) chroma = Math.Min(chroma, target / -low);
                result.Data[i] = Channel(red);
                result.Data[i + 1] = Channel(green);
                result.Data[i + 2] = Channel(blue);
                result.Data[i + 3] = pixels[i + 3];

                byte Channel(double delta) => (byte)Math.Clamp((int)Math.Round(target + delta * chroma), 0, 255);
            }
        });
        return result;

        float Luma(int i) => 0.299f * pixels[i] + 0.587f * pixels[i + 1] + 0.114f * pixels[i + 2];
        static double Lerp(double a, double b, double t) => a + (b - a) * t;
        double MedianCast(float[] values)
        {
            var brightBlocks = values.Where((value, i) => paper[i] >= litThreshold && Math.Abs(value) <= 0.2f)
                .Order().ToArray();
            return brightBlocks.Length == 0 ? 0 : brightBlocks[brightBlocks.Length / 2];
        }
    }

    /// <summary>Divides each channel by a smooth estimate of the paper (block-wise bright pixels, spread over
    /// neighbouring blocks so text and small marks do not count, then smoothed and interpolated).</summary>
    internal static RgbaImage Flatten(RgbaImage src, CancellationToken cancel = default)
    {
        int w = src.Width, h = src.Height;
        int block = Math.Max(8, Math.Max(w, h) / 40);
        int bw = (w + block - 1) / block, bh = (h + block - 1) / block;
        var bg = new float[3][];
        for (int c = 0; c < 3; c++) bg[c] = new float[bw * bh];
        var s = src.Data;
        Parallel.For(0, bh, new ParallelOptions { CancellationToken = cancel }, by =>
        {
            var lumas = new List<(float L, int I)>(block * block);
            for (int bx = 0; bx < bw; bx++)
            {
                lumas.Clear();
                int x0 = bx * block, y0 = by * block, x1 = Math.Min(w, x0 + block), y1 = Math.Min(h, y0 + block);
                for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    int i = (y * w + x) * 4;
                    lumas.Add((0.299f * s[i] + 0.587f * s[i + 1] + 0.114f * s[i + 2], i));
                }
                lumas.Sort((a, b) => b.L.CompareTo(a.L));
                int take = Math.Max(1, lumas.Count / 10);
                double r = 0, g = 0, b2 = 0;
                for (int k = 0; k < take; k++) { int i = lumas[k].I; r += s[i]; g += s[i + 1]; b2 += s[i + 2]; }
                int o = by * bw + bx;
                bg[0][o] = (float)(r / take); bg[1][o] = (float)(g / take); bg[2][o] = (float)(b2 / take);
            }
        });
        for (int c = 0; c < 3; c++)
        {
            bg[c] = MaxFilter(bg[c], bw, bh);
            bg[c] = Box(Box(bg[c], bw, bh), bw, bh);
        }
        var outImg = new RgbaImage(w, h);
        var d = outImg.Data;
        Parallel.For(0, h, new ParallelOptions { CancellationToken = cancel }, y =>
        {
            double fy = Math.Clamp((y + 0.5) / block - 0.5, 0, bh - 1);
            int y0 = (int)fy, y1 = Math.Min(bh - 1, y0 + 1);
            double ty = fy - y0;
            for (int x = 0; x < w; x++)
            {
                double fx = Math.Clamp((x + 0.5) / block - 0.5, 0, bw - 1);
                int x0 = (int)fx, x1 = Math.Min(bw - 1, x0 + 1);
                double tx = fx - x0;
                int i = (y * w + x) * 4;
                for (int c = 0; c < 3; c++)
                {
                    var b = bg[c];
                    double v = (b[y0 * bw + x0] * (1 - tx) + b[y0 * bw + x1] * tx) * (1 - ty) + (b[y1 * bw + x0] * (1 - tx) + b[y1 * bw + x1] * tx) * ty;
                    d[i + c] = (byte)Math.Clamp((int)Math.Round(s[i + c] / Math.Max(v, 8) * PaperWhite), 0, 255);
                }
                d[i + 3] = s[i + 3];
            }
        });
        return outImg;
    }

    /// <summary>Maps the darkest ink (1st percentile of luma) to black and the paper to white; <paramref name="gamma"/>
    /// above 1 darkens mid tones (stronger text).</summary>
    internal static void Stretch(RgbaImage img, double gamma)
    {
        var d = img.Data;
        var hist = new int[256];
        for (int i = 0; i < d.Length; i += 4) hist[(int)(0.299 * d[i] + 0.587 * d[i + 1] + 0.114 * d[i + 2])]++;
        long n = d.Length / 4, acc = 0;
        int black = 0;
        for (int v = 0; v < 256; v++) { acc += hist[v]; if (acc >= n / 100) { black = v; break; } }
        double lo = Math.Min(black, 80) * 0.85, hi = PaperWhite - 6;
        var lut = new byte[256];
        for (int v = 0; v < 256; v++)
        {
            double t = Math.Clamp((v - lo) / (hi - lo), 0, 1);
            lut[v] = (byte)Math.Round(255 * Math.Pow(t, gamma));
        }
        for (int i = 0; i < d.Length; i += 4) { d[i] = lut[d[i]]; d[i + 1] = lut[d[i + 1]]; d[i + 2] = lut[d[i + 2]]; }
    }

    private static void ToGray(RgbaImage img, bool blackWhite)
    {
        var d = img.Data;
        int threshold = 0;
        if (blackWhite)
        {
            var hist = new int[256];
            for (int i = 0; i < d.Length; i += 4) hist[(int)(0.299 * d[i] + 0.587 * d[i + 1] + 0.114 * d[i + 2])]++;
            threshold = Otsu(hist);
        }
        for (int i = 0; i < d.Length; i += 4)
        {
            int l = (int)(0.299 * d[i] + 0.587 * d[i + 1] + 0.114 * d[i + 2]);
            byte v = blackWhite ? (byte)(l > threshold ? 255 : 0) : (byte)l;
            d[i] = d[i + 1] = d[i + 2] = v;
        }
    }

    internal static int Otsu(int[] hist)
    {
        long total = hist.Sum(v => (long)v), sumAll = 0;
        for (int i = 0; i < hist.Length; i++) sumAll += (long)i * hist[i];
        long wB = 0, sumB = 0;
        double best = -1;
        int t = 0;
        for (int i = 0; i < hist.Length; i++)
        {
            wB += hist[i];
            if (wB == 0) continue;
            long wF = total - wB;
            if (wF == 0) break;
            sumB += (long)i * hist[i];
            double mB = (double)sumB / wB, mF = (double)(sumAll - sumB) / wF;
            double between = (double)wB * wF * (mB - mF) * (mB - mF);
            if (between > best) { best = between; t = i; }
        }
        return t;
    }

    private static float[] MaxFilter(float[] a, int w, int h)
    {
        var o = new float[a.Length];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            float m = 0;
            for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int xx = x + dx, yy = y + dy;
                if (xx >= 0 && yy >= 0 && xx < w && yy < h) m = Math.Max(m, a[yy * w + xx]);
            }
            o[y * w + x] = m;
        }
        return o;
    }

    private static float[] Box(float[] a, int w, int h)
    {
        var o = new float[a.Length];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            float sum = 0;
            int n = 0;
            for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int xx = x + dx, yy = y + dy;
                if (xx >= 0 && yy >= 0 && xx < w && yy < h) { sum += a[yy * w + xx]; n++; }
            }
            o[y * w + x] = sum / n;
        }
        return o;
    }
}
