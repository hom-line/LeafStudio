using System.Text.Json;
using DuplexScanPDF.Dsp;
using P = (double X, double Y);

namespace DuplexScanPDF.Dsp.Handwriting;

/// <summary>glyphsense_handfont_gs01's neat layout and page_ink, using only author-owned glyphs.</summary>
internal sealed class HandFont
{
    private sealed class Item
    {
        public required string Char, Category, Variant, SampleSet;
        public required double[] Box;
        public required P[][] Strokes;
    }

    private sealed class Layout
    {
        public List<P[]> Strokes = [];
        public List<string> Missing = [];
    }

    private readonly record struct Metrics(double Cap, double Baseline, double HanziH, double HanziMid);
    private readonly Dictionary<string, Dictionary<string, Item>> _glyphs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Item> _neat = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Metrics> _metrics = new(StringComparer.Ordinal);
    private static readonly string[] Styles = ["standard", "natural", "fast"];
    private static readonly HashSet<string> Categories = ["upper", "lower", "digit", "punct", "math", "hanzi"];
    private static readonly HashSet<string> Latin = ["upper", "lower", "digit", "punct"];
    private static readonly HashSet<string> WidePunct = Py.Chars("，。、；：？！「」（）").ToHashSet(StringComparer.Ordinal);
    private static readonly HashSet<string> Ascenders = Py.Chars("bdfhklt").ToHashSet(StringComparer.Ordinal);
    private static readonly HashSet<string> Descenders = Py.Chars("gpqy").ToHashSet(StringComparer.Ordinal);
    private static readonly HashSet<string> FullHeight = ["?", "!"];
    private static readonly Dictionary<string, (string Edge, double At)> PunctAnchor = new(StringComparer.Ordinal)
    {
        ["."] = ("bottom", 0.0), [","] = ("top", -.12), [";"] = ("bottom", .12),
        [":"] = ("bottom", 0.0), ["_"] = ("middle", .1), ["-"] = ("middle", -.33), ["~"] = ("middle", -.33),
    };
    private static readonly object SharedLock = new();
    private static HandFont? _shared;
    private static string? _sharedKey;

    private HandFont(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = doc.RootElement;
        if (root.GetProperty("license").GetString() != "author-owned")
            throw new InvalidDataException("HandFont only uses an author-owned template bank");
        var items = root.GetProperty("items").EnumerateArray().Select(Parse).ToList();
        // Python's stable sort: preferred sample set, then main, then original file order.
        var ordered = items.OrderBy(it => it.SampleSet != "main").ThenBy(it => it.SampleSet != "main");
        foreach (var it in ordered)
        {
            if (!Categories.Contains(it.Category)) continue;
            if (!_glyphs.TryGetValue(it.Char, out var variants)) _glyphs[it.Char] = variants = new(StringComparer.Ordinal);
            variants.TryAdd(it.Variant, it);
        }
        if (_glyphs.Count == 0) throw new InvalidDataException("no text glyphs in template bank");
        var imitatedChars = new HashSet<string>(StringComparer.Ordinal);
        foreach (var original in AuthorBank.LoadImitated(ImitatedPath()))
        {
            if (_glyphs.ContainsKey(original.Char) && !imitatedChars.Contains(original.Char)) continue;
            if (!Categories.Contains(original.Category)) continue;
            var it = new Item { Char = original.Char, Category = original.Category, Variant = original.Variant,
                SampleSet = "main", Box = original.Box, Strokes = original.Strokes };
            if (!_glyphs.TryGetValue(it.Char, out var variants)) _glyphs[it.Char] = variants = new(StringComparer.Ordinal);
            variants.TryAdd(it.Variant, it);
            imitatedChars.Add(it.Char);
        }
        foreach (string v in Styles) _metrics[v] = Measure(items, v);
    }

    internal static void Forget()
    {
        lock (SharedLock) { _shared = null; _sharedKey = null; }
    }

    private static string? ImitatedPath() => Environment.GetEnvironmentVariable("LEAF_HANDFONT_IMITATED_PATH");

    private static HandFont Shared()
    {
        lock (SharedLock)
        {
            string path = AuthorBank.BankPath() ?? throw new FileNotFoundException("author bank");
            var bank = new FileInfo(path);
            if (!bank.Exists) throw new FileNotFoundException("author bank", path);
            string imitatedPath = ImitatedPath() ?? Path.Combine(Path.GetDirectoryName(path)!, "imitated_glyphs_gs04.json");
            var extra = new FileInfo(imitatedPath);
            string key = path + "|" + bank.Length + "|" + bank.LastWriteTimeUtc.Ticks + "|" +
                (extra.Exists ? extra.Length + "|" + extra.LastWriteTimeUtc.Ticks : "missing");
            if (_shared is null || _sharedKey != key) { _shared = new HandFont(path); _sharedKey = key; }
            return _shared;
        }
    }

    private static Item Parse(JsonElement it) => new()
    {
        Char = it.GetProperty("char").GetString()!, Category = it.GetProperty("category").GetString()!,
        Variant = it.GetProperty("variant").GetString()!,
        SampleSet = it.TryGetProperty("sample_set", out var sample) ? sample.GetString() ?? "main" : "main",
        Box = it.GetProperty("box").EnumerateArray().Select(v => v.GetDouble()).ToArray(),
        Strokes = it.GetProperty("strokes").EnumerateArray()
            .Select(s => s.EnumerateArray().Select(p => (p[0].GetDouble(), p[1].GetDouble())).ToArray()).ToArray(),
    };

    private static double Median(List<double> values, double fallback)
    {
        if (values.Count == 0) return fallback;
        values.Sort();
        int n = values.Count;
        return (n & 1) != 0 ? values[n / 2] : (values[n / 2 - 1] + values[n / 2]) / 2;
    }

    private static Metrics Measure(List<Item> items, string variant)
    {
        var same = items.Where(i => i.Variant == variant).ToList();
        var upper = same.Where(i => i.Category == "upper").Select(i => i.Box).ToList();
        var hanzi = same.Where(i => i.Category is "hanzi" or "math").Select(i => i.Box).ToList();
        return new Metrics(
            Median(upper.Select(b => b[3] - b[1]).ToList(), .56),
            Median(upper.Select(b => b[3]).ToList(), .74),
            Median(hanzi.Select(b => b[3] - b[1]).ToList(), .18),
            Median(hanzi.Select(b => (b[1] + b[3]) / 2).ToList(), .49));
    }

    private static (double X0, double Y0, double X1, double Y1) Box(IEnumerable<P[]> strokes)
    {
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        foreach (var s in strokes) foreach (var p in s)
        {
            minX = Math.Min(minX, p.X); minY = Math.Min(minY, p.Y);
            maxX = Math.Max(maxX, p.X); maxY = Math.Max(maxY, p.Y);
        }
        return (minX, minY, maxX, maxY);
    }

    private static List<P> Rdp(IReadOnlyList<P> points, double eps)
    {
        if (points.Count < 3) return points.ToList();
        var (x0, y0) = points[0]; var (x1, y1) = points[^1];
        double dx = x1 - x0, dy = y1 - y0;
        double n = Py.Hypot(dx, dy), far = -1.0;
        int idx = 0;
        for (int i = 1; i < points.Count - 1; i++)
        {
            var (x, y) = points[i];
            double d = n > 1e-12 ? Math.Abs(dy * (x - x0) - dx * (y - y0)) / n : Py.Hypot(x - x0, y - y0);
            if (d > far) { far = d; idx = i; }
        }
        if (far <= eps) return [points[0], points[^1]];
        var left = Rdp(points.Take(idx + 1).ToArray(), eps);
        var right = Rdp(points.Skip(idx).ToArray(), eps);
        left.RemoveAt(left.Count - 1);
        left.AddRange(right);
        return left;
    }

    private static P[][] Neaten(P[][] strokes)
    {
        var pts = strokes.SelectMany(s => s).ToArray();
        if (pts.Length == 0) return [];
        var box = Box(strokes);
        double size = Math.Max(Math.Max(box.X1 - box.X0, box.Y1 - box.Y0), 1e-9);
        double t = Math.Tan(Py.Radians(12.0));
        var output = new P[strokes.Length][];
        for (int s = 0; s < strokes.Length; s++)
        {
            var q = Rdp(strokes[s], .025 * size).ToArray();
            for (int i = 1; i < q.Length; i++)
            {
                double dx = q[i].X - q[i - 1].X, dy = q[i].Y - q[i - 1].Y;
                if (Math.Abs(dy) <= t * Math.Abs(dx)) q[i].Y = q[i - 1].Y;
                else if (Math.Abs(dx) <= t * Math.Abs(dy)) q[i].X = q[i - 1].X;
            }
            output[s] = q;
        }
        return output;
    }

    private Item Neat(string ch, string variant)
    {
        string key = ch + "\0" + variant;
        if (_neat.TryGetValue(key, out var it)) return it;
        var source = _glyphs[ch][variant];
        var strokes = Neaten(source.Strokes);
        var b = Box(strokes);
        it = new Item { Char = source.Char, Category = source.Category, Variant = source.Variant,
            SampleSet = source.SampleSet, Strokes = strokes, Box = [b.X0, b.Y0, b.X1, b.Y1] };
        return _neat[key] = it;
    }

    private string Pick(string ch) => _glyphs[ch].ContainsKey("standard") ? "standard"
        : Styles.First(_glyphs[ch].ContainsKey);

    private static (double Top, double Bottom)? LatinBox(string ch, string category, double cap)
    {
        if (category is "upper" or "digit" || FullHeight.Contains(ch)) return (-cap, 0.0);
        if (category != "lower") return null;
        double xh = .64 * cap;
        if (ch == "j") return (-.86 * cap, .34 * cap);
        if (Descenders.Contains(ch)) return (-xh, .34 * cap);
        if (ch == "t") return (-.84 * cap, 0.0);
        if (ch == "i") return (-.84 * cap, 0.0);
        if (Ascenders.Contains(ch)) return (-1.02 * cap, 0.0);
        return (-xh, 0.0);
    }

    private (List<P[]> Strokes, double Advance) Place(Item it, string variant, double size, double x, double baseline)
    {
        double x0 = it.Box[0], y0 = it.Box[1], x1 = it.Box[2], y1 = it.Box[3];
        double w = Math.Max(x1 - x0, 1e-6), h = Math.Max(y1 - y0, 1e-6);
        string ch = it.Char, cat = it.Category;
        double cap = .70 * size;
        List<P[]> Map(Func<P, P> f) => it.Strokes.Select(s => s.Select(f).ToArray()).ToList();
        if (Latin.Contains(cat) && !WidePunct.Contains(ch))
        {
            var topBottom = LatinBox(ch, FullHeight.Contains(ch) ? "upper" : cat, cap);
            double k;
            List<P[]> result;
            if (topBottom is { } tb && w / h < 3)
            {
                double top = tb.Top, bottom = tb.Bottom;
                k = (bottom - top) / h;
                result = Map(p => (x + (p.X - x0) * k, baseline + top + (p.Y - y0) * k));
            }
            else if (PunctAnchor.TryGetValue(ch, out var anchor))
            {
                var m = _metrics[variant];
                k = cap / m.Cap;
                double reference = anchor.Edge switch { "bottom" => y1, "top" => y0, _ => (y0 + y1) / 2 };
                result = Map(p => (x + (p.X - x0) * k, baseline + anchor.At * cap + (p.Y - reference) * k));
            }
            else
            {
                var m = _metrics[variant];
                k = cap / m.Cap;
                result = Map(p => (x + (p.X - x0) * k, baseline + (p.Y - m.Baseline) * k));
            }
            return (result, w * k + .10 * size);
        }
        if (WidePunct.Contains(ch))
        {
            var m = _metrics[variant];
            double k = cap / m.Cap, em = 1.08 * size;
            return (Map(p => (x + .15 * em + (p.X - x0) * k, baseline + (p.Y - y1) * k)), em);
        }
        if (cat == "math")
        {
            double k = .58 * size / Math.Max(w, h);
            double cx = (x0 + x1) / 2, cy = (y0 + y1) / 2;
            double mid = baseline - .31 * cap / .70 * .70;
            double adv = w * k + 2 * .10 * size;
            return (Map(p => (x + adv / 2 + (p.X - cx) * k, mid + (p.Y - cy) * k)), adv);
        }
        {
            double em = 1.08 * size;
            double k = .92 * size / Math.Max(w, h);
            double cx = (x0 + x1) / 2, cy = (y0 + y1) / 2;
            double mid = baseline - .38 * size;
            return (Map(p => (x + em / 2 + (p.X - cx) * k, mid + (p.Y - cy) * k)), em);
        }
    }

    private static bool IsSpace(string ch)
    {
        int c = char.ConvertToUtf32(ch, 0);
        return c is >= 9 and <= 13 or >= 28 and <= 32 or 0x85 or 0xA0 or 0x1680 or
            >= 0x2000 and <= 0x200A or 0x2028 or 0x2029 or 0x202F or 0x205F or 0x3000;
    }

    private static bool IsCjk(string ch) =>
        (Py.Compare(ch, "　") >= 0 && Py.Compare(ch, "鿿") <= 0) ||
        (Py.Compare(ch, "＀") >= 0 && Py.Compare(ch, "￯") <= 0);

    private static List<string> Words(string line)
    {
        var output = new List<string>();
        string buf = "";
        foreach (string ch in Py.Chars(line))
        {
            if (IsSpace(ch))
            {
                if (buf.Length > 0 && !IsSpace(Py.Chars(buf).Last())) { output.Add(buf); buf = ""; }
                buf += ch;
            }
            else if (IsCjk(ch))
            {
                if (buf.Length > 0) { output.Add(buf); buf = ""; }
                output.Add(ch);
            }
            else
            {
                if (buf.Length > 0 && IsSpace(Py.Chars(buf).Last())) { output.Add(buf); buf = ""; }
                buf += ch;
            }
        }
        if (buf.Length > 0) output.Add(buf);
        return output;
    }

    private double MeasureWord(string word, double size)
    {
        double total = 0.0;
        foreach (string ch in Py.Chars(word))
        {
            if (_glyphs.TryGetValue(ch, out var variants))
            {
                string v = Styles.First(variants.ContainsKey);
                total += Place(variants[v], v, size, 0.0, 0.0).Advance;
            }
            else total += (IsCjk(ch) ? 1.08 : .6) * size;
        }
        return total;
    }

    private Layout MakeLayout(string text, double size, double maxWidth)
    {
        var output = new Layout();
        double lineH = 1.55 * size, x = 0.0, baseline = size;
        foreach (string rawLine in text.Split('\n'))
        {
            foreach (string word in Words(rawLine))
            {
                if (Py.Chars(word).All(IsSpace)) { x += .32 * size * Py.Len(word); continue; }
                double width = MeasureWord(word, size);
                if (maxWidth != 0 && x > 0 && x + width > maxWidth) { x = 0.0; baseline += lineH; }
                foreach (string ch in Py.Chars(word))
                {
                    if (maxWidth != 0 && x > 0 && IsCjk(ch) && x + 1.08 * size > maxWidth)
                    { x = 0.0; baseline += lineH; }
                    if (!_glyphs.ContainsKey(ch))
                    {
                        if (!output.Missing.Contains(ch)) output.Missing.Add(ch);
                        double w = (IsCjk(ch) ? 1.08 : .6) * size;
                        x += w;
                        continue;
                    }
                    string variant = Pick(ch);
                    var item = Neat(ch, variant);
                    var placed = Place(item, variant, size, x, baseline);
                    output.Strokes.AddRange(placed.Strokes);
                    x += placed.Advance;
                }
            }
            x = 0.0; baseline += lineH;
        }
        return output;
    }

    private static P[] Smooth(P[] points)
    {
        if (points.Length < 3) return points.ToArray();
        var ext = new P[points.Length + 2];
        ext[0] = points[0]; points.CopyTo(ext, 1); ext[^1] = points[^1];
        var output = new List<P> { points[0] };
        for (int i = 1; i < ext.Length - 2; i++)
        {
            var p0 = ext[i - 1]; var p1 = ext[i]; var p2 = ext[i + 1]; var p3 = ext[i + 2];
            for (int k = 1; k <= 6; k++)
            {
                double t = (double)k / 6, t2 = t * t, t3 = t2 * t;
                double F(double a, double b, double c, double d) =>
                    .5 * ((2 * b) + (-a + c) * t + (2 * a - 5 * b + 4 * c - d) * t2 +
                          (-a + 3 * b - 3 * c + d) * t3);
                output.Add((F(p0.X, p1.X, p2.X, p3.X), F(p0.Y, p1.Y, p2.Y, p3.Y)));
            }
        }
        return output.ToArray();
    }

    internal static HwFont Create(string text, int fontSize, double pageWidthPx, double pageHeightPx)
    {
        var font = Shared();
        // The Python command calls layout with defaults first to return missing glyphs before drawing any ink.
        string missing = string.Concat(Py.Chars(text).Where(ch => !IsSpace(ch) && !font._glyphs.ContainsKey(ch))
            .Distinct(StringComparer.Ordinal));
        if (missing.Length > 0) return new HwFont(missing, []);
        double pw = pageWidthPx, ph = pageHeightPx;
        double pageHPt = ph >= pw ? 842.0 : 595.0;
        double pageWPt = pageHPt * pw / ph;
        double size = fontSize;
        var layout = font.MakeLayout(text, size, .86 * pageWPt);
        if (layout.Missing.Count > 0) return new HwFont(string.Concat(layout.Missing), []);
        if (layout.Strokes.Count == 0) return new HwFont("", []);
        var box = Box(layout.Strokes);
        double cx = (box.X0 + box.X1) / 2, cy = (box.Y0 + box.Y1) / 2;
        double minW = 1.5 / pageWPt, minH = 1.5 / pageHPt;
        var output = new List<HwFontStroke>();
        foreach (var stroke in layout.Strokes)
        {
            var pts = Smooth(stroke);
            var nx = pts.Select(p => .5 + (p.X - cx) / pageWPt).ToArray();
            var ny = pts.Select(p => .5 + (p.Y - cy) / pageHPt).ToArray();
            double left = nx.Min(), right = nx.Max(), top = ny.Min(), bottom = ny.Max();
            double w = Math.Max(right - left, minW), h = Math.Max(bottom - top, minH);
            left -= (w - (right - left)) / 2; top -= (h - (bottom - top)) / 2;
            output.Add(new HwFontStroke(left + w / 2, top + h / 2, w, h,
                nx.Zip(ny, (x, y) => ((x - left) / w, (y - top) / h)).ToList()));
        }
        return new HwFont("", output);
    }
}
