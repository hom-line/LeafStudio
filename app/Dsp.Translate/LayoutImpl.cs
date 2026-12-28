using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Notes.Engine;
using SkiaSharp;

namespace DuplexScanPDF.Translate;

internal static class LayoutImpl
{
    private static bool Cjk(int c) => c is >= 0x3000 and <= 0x30ff or >= 0x3400 and <= 0x9fff
        or >= 0xac00 and <= 0xd7af or >= 0xf900 and <= 0xfaff or >= 0xff00 and <= 0xffef;
    internal static double RoughMeasure(string text, double size)
    {
        double result = 0, compensation = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            double value = Cjk(rune.Value) ? size : .55 * size;
            double next = result + value;
            compensation += Math.Abs(result) >= Math.Abs(value) ? (result - next) + value : (value - next) + result;
            result = next;
        }
        result += compensation;
        return result;
    }
    internal static IReadOnlyList<string> Wrap(string text, double width, double size, MeasureText? measure)
    {
        measure ??= RoughMeasure;
        var lines = new List<string>();
        foreach (var para in text.Split('\n'))
        {
            var tokens = new List<string>();
            string run = ""; int kind = -1;
            void Flush() { if (run.Length > 0) tokens.Add(run); run = ""; }
            foreach (var rune in para.EnumerateRunes())
            {
                string s = rune.ToString();
                int next = Cjk(rune.Value) ? 0 : RuneWhite(rune) ? 2 : 1;
                if (next == 0) { Flush(); tokens.Add(s); kind = -1; }
                else { if (next != kind) Flush(); run += s; kind = next; }
            }
            Flush();
            string cur = "";
            foreach (string tok in tokens)
            {
                string cand = cur + tok;
                if (string.IsNullOrWhiteSpace(cur) && string.IsNullOrWhiteSpace(tok)) continue;
                if (measure(cand.TrimEnd(), size) <= width) { cur = cand; continue; }
                if (!string.IsNullOrWhiteSpace(cur)) { lines.Add(cur.TrimEnd()); cur = string.IsNullOrWhiteSpace(tok) ? "" : tok; }
                else cur = tok;
                if (measure(cur, size) > width && Py.Length(cur) > 1)
                {
                    // Copilot review B: the same cuts as Python (shorten one code point at a time), on a code point
                    // array, so a long word does not re-slice the string on every step
                    var runes = cur.EnumerateRunes().Select(r => r.ToString()).ToArray();
                    int start = 0;
                    string Piece(int from, int to) => string.Concat(runes.AsSpan(from, to - from).ToArray());
                    while (runes.Length - start > 1 && measure(Piece(start, runes.Length), size) > width)
                    {
                        int cut = runes.Length - start;
                        while (cut > 1 && measure(Piece(start, start + cut), size) > width) cut--;
                        lines.Add(Piece(start, start + cut)); start += cut;
                    }
                    cur = Piece(start, runes.Length);
                }
            }
            if (!string.IsNullOrWhiteSpace(cur) || lines.Count == 0) lines.Add(cur.TrimEnd());
        }
        return lines;
    }
    private static bool RuneWhite(System.Text.Rune r) => System.Text.Rune.IsWhiteSpace(r);
    internal static (double Size, IReadOnlyList<string> Lines) FitText(string text, double width, double height, double start, MeasureText? measure)
    {
        double size = Math.Max(PageLayout.MinFont, start);
        while (true)
        {
            var lines = Wrap(text, width, size, measure);
            if (lines.Count * size * PageLayout.LineGap <= height + .01 || size <= PageLayout.MinFont) return (size, lines);
            size = Math.Max(PageLayout.MinFont, Py.Round(size * .9, 2));
        }
    }
    internal static double[] ExpandDown(double[] b, IEnumerable<double[]> obstacles, double pageHeight, double margin)
    {
        double limit = Math.Max(b[3], pageHeight - margin);
        foreach (var o in obstacles)
            if (o[1] >= b[3] - .5 && Math.Min(b[2], o[2]) - Math.Max(b[0], o[0]) > 1)
                limit = Math.Min(limit, o[1] - 1);
        return [b[0], b[1], b[2], Math.Max(b[3], limit)];
    }
    internal static BoxPlan PlanBox(string text, double[] box, IEnumerable<double[]> obstacles, double pageHeight, double start, MeasureText? measure)
    {
        var (size, lines) = FitText(text, Math.Max(4, box[2] - box[0]), Math.Max(4, box[3] - box[1]), start, measure);
        if (size >= start * PageLayout.KeepRatio) return new(box, size, lines, false);
        var grown = ExpandDown(box, obstacles, pageHeight, PageLayout.BottomMargin);
        if (grown[3] > box[3] + .5)
        {
            var (gs, gl) = FitText(text, Math.Max(4, box[2] - box[0]), Math.Max(4, grown[3] - grown[1]), start, measure);
            if (gs > size) return new([box[0], box[1], box[2], Math.Max(box[3], box[1] + gl.Count * gs * PageLayout.LineGap + PageLayout.Pad)], gs, gl, true);
        }
        return new(box, size, lines, false);
    }
    internal static Calibration Calibrate(string text, double[] box, double size, IReadOnlyList<double>? baselines, MeasureText? measure)
    {
        double y0 = box[1], y1 = box[3], width = Math.Max(4, box[2] - box[0]);
        size = Math.Max(PageLayout.MinFont, size);
        var basis = (baselines ?? []).Where(v => v >= y0 - 1 && v <= y1 + size).ToList();
        if (basis.Count == 0) basis.Add(y0 + (1 - PageLayout.Descent) * size);
        var gaps = basis.Zip(basis.Skip(1), (a, b) => b - a).Where(v => v > .5).Order().ToArray();
        double pitch = Math.Max(gaps.Length > 0 ? gaps[gaps.Length / 2] : size * PageLayout.LineGap, size * 1.05);
        double top = basis[0] - y0, f = 1;
        while (true)
        {
            double s = size * f;
            var lines = Wrap(text, width, s, measure);
            var ys = Enumerable.Range(0, lines.Count).Select(k => f == 1
                ? k < basis.Count ? basis[k] : basis[^1] + (k - basis.Count + 1) * pitch
                : y0 + top * f + k * pitch * f).ToArray();
            string? status = ys[^1] + PageLayout.Descent * s <= y1 + PageLayout.BaselineTol ? f == 1 ? "exact" : "scaled"
                : s <= PageLayout.MinFont + 1e-6 ? "overflow" : null;
            if (status is not null) return new(lines, Py.Round(s, 2), ys.Select(v => Py.Round(v, 2)).ToArray(), Py.Round(f, 3), status);
            f = Math.Max(PageLayout.MinFont / size, f * .94);
        }
    }
    internal static double[] DominantColor(ReadOnlySpan<byte> samples, int channels, double[]? fallback)
    {
        if (channels < 3 || samples.Length < channels) return fallback ?? [1, 1, 1];
        var bins = new Dictionary<int, long[]>();
        foreach (int k in Enumerable.Range(0, samples.Length / channels).Select(i => i * channels))
        {
            int key = (samples[k] >> 4) << 8 | (samples[k + 1] >> 4) << 4 | (samples[k + 2] >> 4);
            if (!bins.TryGetValue(key, out var a)) bins[key] = a = new long[4];
            a[0] += samples[k]; a[1] += samples[k + 1]; a[2] += samples[k + 2]; a[3]++;
        }
        var best = bins.Values.Aggregate((a, b) => b[3] > a[3] ? b : a);
        return [Py.Round((double)best[0] / best[3] / 255, 3), Py.Round((double)best[1] / best[3] / 255, 3), Py.Round((double)best[2] / best[3] / 255, 3)];
    }
    internal static double[] TextColor(int colour, double[] bg)
    {
        double[] c = [((colour >> 16) & 255) / 255.0, ((colour >> 8) & 255) / 255.0, (colour & 255) / 255.0];
        static double Lum(double[] x) => .2126 * x[0] + .7152 * x[1] + .0722 * x[2];
        return Math.Abs(Lum(c) - Lum(bg)) >= .35 ? c : [0, 0, 0];
    }
    internal static JsonObject Summarize(IEnumerable<JsonObject?> results)
    {
        var r = results.Where(x => x is not null).Cast<JsonObject>().ToList();
        var scales = r.Select(x => Py.Num(x["scale"])).ToArray();
        return new JsonObject { ["placed"] = r.Count, ["exact"] = r.Count(x => Py.Str(x["status"]) == "exact"),
            ["scaled"] = r.Count(x => Py.Str(x["status"]) == "scaled"), ["overflow"] = r.Count(x => Py.Str(x["status"]) == "overflow"),
            ["moved"] = r.Count(x => Py.Bool(x["moved"])), ["min_scale"] = scales.Length > 0 ? Py.Round(scales.Min(), 3) : 1,
            ["mean_scale"] = scales.Length > 0 ? Py.Round(scales.Average(), 3) : 1 };
    }
    internal static IReadOnlyList<double[]> FrameBoxes(PageWork page, string layout, double pageWidth)
    {
        double k = page.Origin == "ocr" && page.Width != 0 ? pageWidth / (layout == PageLayout.Mirror ? 2 : 1) / page.Width : 1;
        double half = layout == PageLayout.Mirror ? pageWidth / 2 : 0;
        var result = new List<double[]>();
        foreach (var b in page.Translatable())
        {
            result.Add([b.Bbox[0] * k + half, b.Bbox[1] * k, b.Bbox[2] * k + half, b.Bbox[3] * k]);
            if (layout == PageLayout.Mirror) result.Add([b.Bbox[0] * k, b.Bbox[1] * k, b.Bbox[2] * k, b.Bbox[3] * k]);
        }
        return result;
    }
    internal static string? FontFile(string lang, string? folder)
    {
        folder ??= Path.Combine(Environment.GetEnvironmentVariable("WINDIR") ?? @"C:\Windows", "Fonts");
        var names = TextStyle.FontFiles.FirstOrDefault(kv => kv.Key == lang).Value ?? TextStyle.FontFiles[0].Value;
        foreach (var name in names) { string path = Path.Combine(folder, name); if (File.Exists(path)) return path; }
        return null;
    }
    internal static double Measure(string text, double size, string lang, string? path)
    {
        if (lang == "en") return text.EnumerateRunes().Sum(r => r.Value is >= 32 and <= 126
            ? TextOps.HelveticaWidth(r.ToString(), size) : path is null ? RoughMeasure(r.ToString(), size) : LengthPx(r.ToString(), path, 200) * size / 200);
        return path is null ? RoughMeasure(text, size) : LengthPx(text, path, 200) * size / 200;
    }
    private static readonly Dictionary<string, SKTypeface> Faces = new(StringComparer.OrdinalIgnoreCase);
    internal static SKTypeface Face(string? path)
    {
        if (path is null) return SKTypeface.FromFamilyName("Microsoft JhengHei") ?? SKTypeface.Default;
        lock (Faces) { if (!Faces.TryGetValue(path, out var face)) Faces[path] = face = SKTypeface.FromFile(path, 0); return face; }
    }
    // Claude (S4.11 B verification): the advance of each code point in font units, cached per font file, so wrap's
    // many measurements do not create a font and look up glyphs again each time (as HeaderFooter.AdvanceUnits).
    private static readonly Dictionary<string, (int Upem, Dictionary<int, float> Units)> Advances = new(StringComparer.OrdinalIgnoreCase);
    private static double LengthPx(string text, string path, int px)
    {
        (int upem, Dictionary<int, float> units) entry;
        lock (Advances)
        {
            if (!Advances.TryGetValue(path, out entry))
            {
                var face = Face(path);
                Advances[path] = entry = (Math.Max(1, face.UnitsPerEm), new Dictionary<int, float>());
            }
        }
        double total = 0;
        SKFont? font = null;
        try
        {
            foreach (var rune in text.EnumerateRunes())
            {
                float u;
                lock (Advances)
                {
                    if (!entry.units.TryGetValue(rune.Value, out u))
                    {
                        font ??= new SKFont(Face(path), entry.upem) { LinearMetrics = true, Subpixel = true, Hinting = SKFontHinting.None };
                        u = font.GetGlyphWidths([font.GetGlyph(rune.Value)])[0];
                        if (entry.units.Count > 20000) entry.units.Clear();
                        entry.units[rune.Value] = u;
                    }
                }
                total += Math.Floor(u * px / entry.upem + .5);
            }
        }
        finally { font?.Dispose(); }
        return total;
    }
}

internal sealed class EngineSourcesImpl(IPdfEngine engine)
{
    private readonly Dictionary<string, IReadOnlyList<PdfPageSize>> sizes = new(StringComparer.OrdinalIgnoreCase);
    private (string Path, int Page, RgbaImage Image)? picture;
    internal (double Width, double Height, int Rotation) Page(string path, int page)
    {
        if (!sizes.TryGetValue(path, out var pages)) sizes[path] = pages = engine.Inspect(path).PageSizes;
        var p = pages[page]; return (p.Width, p.Height, p.Rotation);
    }
    internal double[] Colour(string path, int page, double[] box)
    {
        try
        {
            if (picture is null || picture.Value.Path != path || picture.Value.Page != page)
            {
                var (w, h, _) = Page(path, page);
                var (rw, rh) = PdfImpl.Pixmap(w, h, EngineSources.ColourScale);
                var render = engine.Render(path, page, rw, rh);
                picture = (path, page, PdfImpl.FromBgra(render));
            }
            var im = picture.Value.Image; double k = EngineSources.ColourScale;
            int x0 = (int)Py.Round(box[0] * k, 0), y0 = (int)Py.Round(box[1] * k, 0);
            int x1 = (int)Py.Round(box[2] * k, 0), y1 = (int)Py.Round(box[3] * k, 0);
            // Claude (S4.11 B verification): EngineSources.colour crops and takes the dominant colour directly; only
            // _image_region_color (OCR pages) shrinks the crop by 4 first.
            int cx0 = Math.Max(0, x0), cy0 = Math.Max(0, y0), cx1 = Math.Min(im.Width, Math.Max(x0 + 1, x1)), cy1 = Math.Min(im.Height, Math.Max(y0 + 1, y1));
            if (cx1 <= cx0 || cy1 <= cy0) return [1, 1, 1];
            var rgb = new byte[(cx1 - cx0) * (cy1 - cy0) * 3];
            int j = 0;
            for (int y = cy0; y < cy1; y++)
                for (int x = cx0; x < cx1; x++)
                {
                    int o = (y * im.Width + x) * 4;
                    rgb[j++] = im.Data[o]; rgb[j++] = im.Data[o + 1]; rgb[j++] = im.Data[o + 2];
                }
            return PageLayout.DominantColor(rgb);
        }
        catch { return [1, 1, 1]; }
    }
}
