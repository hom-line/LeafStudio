using System.Text.Json.Nodes;
using SkiaSharp;

namespace DuplexScanPDF.Collection.Tests;

/// <summary>S4.3c1 X1-X5 (S4_3C_WM_SIGN_SPEC 6.1): the watermark, the header / footer and the export with both,
/// against what tools/s43c_reference.py recorded from the Tk version's own code (--reference43c &lt;folder&gt;).
/// Written by Claude before the implementation was checked; the thresholds are the spec's and fixed.</summary>
internal static partial class Program
{
    private const double StampPointLimit = 1.0;      // X1: watermark position and size, points
    private const double StampPixelMeanLimit = 6.0;  // X1: mean difference per channel over white
    private const double HfPictureShare = 0.01;      // X2: picture position, as a share of the page width

    private static string _ref43c = "", _src43c = "";
    private static JsonObject _json43c = [];

    private static (string Name, Action Body)[] WmHfTests() =>
    [
        ("X1-watermark-pictures", X1),
        ("X2-header-footer-operations", X2),
        ("X3-placeholders-and-page-sets", X3),
        ("X4-export-with-watermark-and-header-footer", X4),
        ("X5-settings", X5),
        ("XP5-export-50-pages-with-watermark-and-header-footer", P5),
    ];

    private const double MarkedSlowerLimit = 1.2;    // spec 6.3: the added time at most 1.2 x the Tk version's

    /// <summary>P5 (spec 6.3): 50 pages (three PDF pages and two pictures, ten times over) exported without and with
    /// a watermark and a header / footer (Chinese and ASCII), median of 5 each: the time the two add is at most
    /// 1.2 x what they add in the Tk version (same computer, same engine).</summary>
    private static void P5()
    {
        var perf = _json43c["perf"]!.AsObject();
        var items = new List<PageItem>();
        for (int k = 0; k < 10; k++)
            items.AddRange(SourceList.ExpandSources([Path.Combine(_src43c, "text3.pdf"), Path.Combine(_src43c, "photo_a.jpg"), Path.Combine(_src43c, "photo_b.png")], _engine));
        items = items.Take((int)perf["pages"]!).ToList();
        var wa = perf["watermark"]!.AsArray();
        var wm = new WatermarkConfig(true, Path.Combine(_src43c, (string)wa[0]!), (string)wa[1]!, (int)wa[2]!, (int)wa[3]!, (int)wa[4]!);
        var hf = HeaderFooter.FromJson(perf["header_footer"]);
        string dir = NewDir("p5");
        var exporter = new CollectionExporter(_engine, _algo);
        var plain = new List<double>();
        var marked = new List<double>();
        for (int run = 0; run < (int)perf["runs"]!; run++)
        {
            foreach (bool withMarks in new[] { false, true })
            {
                string pdf = Path.Combine(dir, $"{(withMarks ? "marked" : "plain")}_{run}.pdf");
                var sw = System.Diagnostics.Stopwatch.StartNew();
                exporter.Export(items, withMarks ? new ExportOptions(Watermark: wm, HeaderFooter: hf) : new ExportOptions(), pdf);
                (withMarks ? marked : plain).Add(sw.Elapsed.TotalSeconds);
                File.Delete(pdf);
            }
        }
        double Median(List<double> v) => v.OrderBy(x => x).ElementAt(v.Count / 2);
        double added = Median(marked) - Median(plain), tkAdded = Num(perf["added_s"]!);
        Measurements["p5_plain_s"] = Math.Round(Median(plain), 4);
        Measurements["p5_marked_s"] = Math.Round(Median(marked), 4);
        Measurements["p5_added_s"] = Math.Round(added, 4);
        Measurements["p5_tk_added_s"] = Math.Round(tkAdded, 4);
        True(tkAdded > 0, $"the Tk version's added time {tkAdded:0.000} s is not positive; measure again");
        True(added <= tkAdded * MarkedSlowerLimit, $"watermark and header / footer add {added:0.000} s; the Tk version {tkAdded:0.000} s (limit x{MarkedSlowerLimit})");
    }

    /// <summary>A PNG as RGBA (straight alpha).</summary>
    private static (byte[] Rgba, int W, int H) Png(string path)
    {
        using var bmp = SKBitmap.Decode(path) ?? throw new InvalidOperationException("cannot read " + path);
        var info = new SKImageInfo(bmp.Width, bmp.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var px = new byte[bmp.Width * bmp.Height * 4];
        using (var image = SKImage.FromBitmap(bmp))
        {
            var h = System.Runtime.InteropServices.GCHandle.Alloc(px, System.Runtime.InteropServices.GCHandleType.Pinned);
            try { True(image.ReadPixels(info, h.AddrOfPinnedObject(), bmp.Width * 4, 0, 0), "read " + path); }
            finally { h.Free(); }
        }
        return (px, bmp.Width, bmp.Height);
    }

    /// <summary>Mean difference per colour channel of two RGBA pictures of one size, each drawn over white.</summary>
    private static double MeanOverWhite(byte[] a, byte[] b)
    {
        long sum = 0;
        for (int i = 0; i < a.Length; i += 4)
            for (int c = 0; c < 3; c++)
            {
                int va = (a[i + c] * a[i + 3] + 255 * (255 - a[i + 3])) / 255;
                int vb = (b[i + c] * b[i + 3] + 255 * (255 - b[i + 3])) / 255;
                sum += Math.Abs(va - vb);
            }
        return (double)sum / (a.Length / 4 * 3);
    }

    // ------------------------------------------------------------------ X1
    /// <summary>X1: 144 pictures (3 pictures x colour / grey x 4 angles x 3 sizes x 2 pages) and opacity 0: position and
    /// size within 1 point, the same pixel size, mean difference over white within 6, the same alpha range.</summary>
    private static void X1()
    {
        int n = 0;
        double worstPoint = 0, worstMean = 0;
        foreach (var c in _json43c["x1"]!.AsArray())
        {
            var cfg = new WatermarkConfig(true, Path.Combine(_src43c, (string)c!["picture"]!), (string)c["color"]!, (int)c["opacity"]!, (int)c["angle"]!, (int)c["size"]!);
            double W = Num(c["W"]!), H = Num(c["H"]!);
            string what = $"x1 case {n} ({(string)c["picture"]!}, {cfg.ColorMode}, {cfg.Opacity}%, {cfg.Angle} deg, {cfg.SizePercent}%, {W}x{H})";
            var s = Watermark.ForPage(cfg, W, H);
            if (c["png"] is null)
            {
                True(s is null, what + ": nothing expected");
                n++;
                continue;
            }
            True(s is not null, what + ": a picture expected");
            var r = c["rect"]!.AsArray();
            double[] want = [Num(r[0]!), Num(r[1]!), Num(r[2]!), Num(r[3]!)], got = [s!.X0, s.Y0, s.X1, s.Y1];
            for (int k = 0; k < 4; k++)
            {
                double d = Math.Abs(want[k] - got[k]);
                worstPoint = Math.Max(worstPoint, d);
                True(d <= StampPointLimit, $"{what}: rect[{k}] {got[k]:0.00} vs {want[k]:0.00}");
            }
            var (theirs, tw, th) = Png(Path.Combine(_ref43c, (string)c["png"]!));
            Eq((tw, th), (s.PixelWidth, s.PixelHeight), what + " pixel size");
            var mine = new byte[s.Bgra.Length];
            for (int i = 0; i < mine.Length; i += 4)
            {
                mine[i] = s.Bgra[i + 2];
                mine[i + 1] = s.Bgra[i + 1];
                mine[i + 2] = s.Bgra[i];
                mine[i + 3] = s.Bgra[i + 3];
            }
            double mean = MeanOverWhite(theirs, mine);
            worstMean = Math.Max(worstMean, mean);
            True(mean <= StampPixelMeanLimit, $"{what}: mean difference {mean:0.000} > {StampPixelMeanLimit}");
            int amin = 255, amax = 0;
            for (int i = 3; i < mine.Length; i += 4) { amin = Math.Min(amin, mine[i]); amax = Math.Max(amax, mine[i]); }
            var alpha = c["alpha"]!.AsArray();
            Eq(((int)alpha[0]!, (int)alpha[1]!), (amin, amax), what + " alpha range");
            n++;
        }
        True(n == 145, $"cases {n}");
        Eq("WATERMARK_IMAGE_MISSING", Code(() => Watermark.ForPage(new WatermarkConfig(true, Path.Combine(_src43c, "nothing.png")), 595, 842)), "missing picture");
        var someStamp = new WatermarkStamp([0, 0, 0, 255], 1, 1, 0, 0, 1, 1);
        foreach (var (w, h) in new[] { (double.NaN, 842.0), (595.0, 0.0), (-1.0, 842.0), (595.0, double.PositiveInfinity) })
        {
            Eq("BAD_ARGUMENT", Code(() => Watermark.ForPageRect(someStamp, w, h)), $"watermark rect for page {w} x {h}");
            Eq("BAD_ARGUMENT", Code(() => HeaderFooter.PageOps(new HeaderFooterConfig(true, new Dictionary<string, string> { ["top-left"] = "x" }), 1, 1, w, h, (_, _, _, _) => new System.Text.Json.Nodes.JsonObject(), "", "")), $"header/footer for page {w} x {h}");
        }
        Measurements["x1_cases"] = n;
        Measurements["x1_worst_point"] = Math.Round(worstPoint, 4);
        Measurements["x1_worst_mean"] = Math.Round(worstMean, 4);
    }

    // ------------------------------------------------------------------ X2
    private static HeaderFooterConfig HfOf(JsonNode c) =>
        new(true, c["texts"]!.AsObject().ToDictionary(k => k.Key, k => (string)k.Value!), Num(c["size"]!), Num(c["margin"]!), (bool)c["skip_first"]!, (string)c["pages"]!);

    /// <summary>X2: page_ops for 26 settings x 3 page sizes x 3 pages: text and invisible operations the same (numbers
    /// within 0.01 point); each picture's edges within 1% of the page width.</summary>
    private static void X2()
    {
        int n = 0, pictures = 0;
        double worstShare = 0;
        foreach (var c in _json43c["x2"]!.AsArray())
        {
            double W = Num(c!["W"]!), H = Num(c["H"]!);
            int page = (int)c["page"]!, total = (int)c["total"]!;
            string what = $"x2 case {(int)c["case"]!} page {page} {W}x{H}";
            var got = HeaderFooter.PageOps(HfOf(c), page, total, W, H,
                (bgra, pw, ph, rect) => new JsonObject { ["Kind"] = "image", ["Rect"] = new JsonArray(rect[0], rect[1], rect[2], rect[3]), ["PixelWidth"] = pw, ["PixelHeight"] = ph },
                "report.pdf", (string)_json43c["date"]!);
            var want = c["ops"]!.AsArray();
            Eq(want.Count, got.Count, what + " operation count (" + string.Join(",", got.Select(o => (string)o!["Kind"]!)) + ")");
            for (int i = 0; i < want.Count; i++)
            {
                var w = want[i]!.AsObject();
                if ((string)w["Kind"]! == "image")
                {
                    Eq("image", (string)got[i]!["Kind"]!, $"{what} op {i} kind");
                    var wr = w["Rect"]!.AsArray();
                    var gr = got[i]!["Rect"]!.AsArray();
                    for (int k = 0; k < 4; k++)
                    {
                        double share = Math.Abs(Num(wr[k]!) - Num(gr[k]!)) / W;
                        worstShare = Math.Max(worstShare, share);
                        True(share <= HfPictureShare, $"{what} op {i} picture rect[{k}] {Num(gr[k]!):0.00} vs {Num(wr[k]!):0.00}");
                    }
                    pictures++;
                }
                else
                {
                    SameJson(w, got[i], $"{what} op {i}");
                }
            }
            n++;
        }
        True(n == 234 && pictures > 100, $"cases {n}, pictures {pictures}");
        Measurements["x2_cases"] = n;
        Measurements["x2_pictures"] = pictures;
        Measurements["x2_worst_picture_share"] = Math.Round(worstShare, 5);
    }

    // ------------------------------------------------------------------ X3
    /// <summary>X3: expand and applies give exactly the Tk version's results.</summary>
    private static void X3()
    {
        int n = 0;
        foreach (var c in _json43c["x3"]!["expand"]!.AsArray())
        {
            string got = HeaderFooter.Expand((string)c!["template"]!, (int)c["page"]!, (int)c["total"]!, (string)c["file"]!, (string)c["date"]!);
            Eq((string)c["result"]!, got, $"expand '{(string)c["template"]!}'");
            n++;
        }
        foreach (var c in _json43c["x3"]!["applies"]!.AsArray())
        {
            var cfg = new HeaderFooterConfig((bool)c!["enabled"]!, c["texts"]!.AsObject().ToDictionary(k => k.Key, k => (string)k.Value!), 10, 28, (bool)c["skip_first"]!, (string)c["pages"]!);
            var want = c["applies"]!.AsArray().Select(v => (bool)v!).ToArray();
            for (int p = 1; p <= 5; p++) Eq(want[p - 1], HeaderFooter.Applies(cfg, p), $"applies page {p} for {c.ToJsonString()}");
            n++;
        }
        Measurements["x3_cases"] = n;
    }

    // ------------------------------------------------------------------ X5
    /// <summary>X5: WatermarkConfig.normalized and HeaderFooter.from_dict / data / active / summary (Chinese and
    /// English) give the Tk version's values.</summary>
    private static void X5()
    {
        int n = 0;
        foreach (var c in _json43c["x5"]!["watermark"]!.AsArray())
        {
            var a = c!["in"]!.AsArray();
            bool enabled = a[0]!.GetValueKind() switch
            {
                System.Text.Json.JsonValueKind.True => true,
                System.Text.Json.JsonValueKind.False => false,
                _ => Num(a[0]!) != 0,
            };
            var got = new WatermarkConfig(enabled, (string)a[1]!, (string)a[2]!, (int)Num(a[3]!), (int)Num(a[4]!), (int)Num(a[5]!)).Normalized();
            var o = c["out"]!.AsArray();
            Eq(((bool)o[0]!, (string)o[1]!, (string)o[2]!, (int)o[3]!, (int)o[4]!, (int)o[5]!),
                (got.Enabled, got.ImagePath, got.ColorMode, got.Opacity, got.Angle, got.SizePercent), "watermark " + a.ToJsonString());
            n++;
        }
        foreach (var c in _json43c["x5"]!["header_footer"]!.AsArray())
        {
            var cfg = HeaderFooter.FromJson(c!["in"]);
            string what = "header / footer " + (c["in"]?.ToJsonString() ?? "null");
            SameJson(c["out"], HeaderFooter.ToJson(cfg), what);
            Eq((bool)c["active"]!, cfg.Active, what + " active");
            Eq((string)c["summary_zh"]!, HeaderFooter.Summary(cfg), what + " summary");
            Eq((string)c["summary_en"]!, HeaderFooter.Summary(cfg, english: true), what + " English summary");
            n++;
        }
        Measurements["x5_cases"] = n;
    }

    // ------------------------------------------------------------------ X4
    /// <summary>X4: five pages (a PDF page, a PDF page turned 90, a JPEG, a PNG with a mosaic, a mirrored PDF page) with
    /// a watermark and a header / footer (Chinese and ASCII) exported: the same pages and sizes, every page rendered
    /// within the A3 parity rule (mean 6) of the Tk version's, the same text on every page (the PDF pages' own text,
    /// the page numbers and the Chinese header), the header / footer on all five pages; sources unchanged.</summary>
    private static void X4()
    {
        var x = _json43c["x4"]!.AsObject();
        var before = Directory.GetFiles(_src43c).ToDictionary(f => f, f => Sha(File.ReadAllBytes(f)));
        var items = x["pages"]!.AsArray().Select(p =>
        {
            var item = SourceList.ExpandSources([Path.Combine(_src43c, (string)p!["file"]!)], _engine).Single(i => i.PdfPage == (int)p["page"]!);
            return item with { PageRotation = (int)p["rotation"]!, MirrorH = (bool)p["mirror_h"]!, MirrorV = (bool)p["mirror_v"]! };
        }).ToList();
        var m = x["mosaic"]!.AsObject();
        var objects = new List<PageObject> { NewObject(items[(int)m["page"]!].Uid, m["object"]!) };
        var wa = x["watermark"]!.AsArray();
        var wm = new WatermarkConfig(true, Path.Combine(_src43c, (string)wa[0]!), (string)wa[1]!, (int)wa[2]!, (int)wa[3]!, (int)wa[4]!);
        var hf = HeaderFooter.FromJson(x["header_footer"]);
        string pdf = Path.Combine(NewDir("out43c-x4"), (string)x["file_name"]!);
        var result = new CollectionExporter(_engine, _algo).Export(items, objects, new ExportOptions(Watermark: wm, HeaderFooter: hf, Date: (string)x["date"]!), pdf);
        var facts = _engine.Inspect(pdf);
        var wantFacts = x["facts"]!.AsObject();
        Eq((int)wantFacts["pages"]!, facts.Pages, "x4 pages");
        Eq(5, result.Metrics.HeaderFooterPages, "x4 header / footer pages");
        string reference = Path.Combine(_ref43c, ((string)x["file"]!).Replace('/', Path.DirectorySeparatorChar));
        double worst = 0;
        for (int i = 0; i < facts.Pages; i++)
        {
            Near((double)wantFacts["sizes"]![i]![0]!, facts.PageSizes[i].Width, $"x4 page {i} width");
            Near((double)wantFacts["sizes"]![i]![1]!, facts.PageSizes[i].Height, $"x4 page {i} height");
            var size = facts.PageSizes[i];
            int w = Math.Max(1, (int)Math.Ceiling(size.Width - 0.001)), h = Math.Max(1, (int)Math.Ceiling(size.Height - 0.001));
            double mean = MeanDiff(_engine.Render(reference, i, w, h).Bgra, _engine.Render(pdf, i, w, h).Bgra);
            worst = Math.Max(worst, mean);
            True(mean <= RenderMeanLimit, $"x4 page {i} mean difference {mean:0.000} > {RenderMeanLimit}");
            string want = Words((string)x["text"]![i]!), got = Words(_engine.PageText(pdf, i));
            Eq(want, got, $"x4 page {i} text");
            True(got.Contains($"{i + 1} / 5", StringComparison.Ordinal), $"x4 page {i}: page number found");
            True(got.Contains("機密文件 x4.pdf", StringComparison.Ordinal), $"x4 page {i}: Chinese header found");
        }
        True(Words(_engine.PageText(pdf, 0)).Contains("Collection text page 1", StringComparison.Ordinal), "x4: the PDF page's own text is still there");
        // the render comparison alone would not notice a faint watermark missing: every page's plan carries it, right
        // after the page (no OCR here), and pages of one size share one picture
        var plan = new PlanBuilder(_engine, _algo).Build(items, objects, new ExportOptions(Watermark: wm, HeaderFooter: hf, Date: (string)x["date"]!, FileName: "x4.pdf"));
        var wmItems = new HashSet<int>();
        for (int i = 0; i < plan.Plan.Pages.Count; i++)
        {
            var ops = plan.Plan.Pages[i]!["Ops"]!.AsArray();
            var first = ops[0]!.AsObject();
            Eq("image", (string)first["Kind"]!, $"x4 page {i}: the watermark comes first");
            var page = facts.PageSizes[i];
            var s = Watermark.ForPage(wm, page.Width, page.Height)!;
            Eq((s.PixelWidth, s.PixelHeight), ((int)first["PixelWidth"]!, (int)first["PixelHeight"]!), $"x4 page {i} watermark pixels");
            wmItems.Add((int)first["Item"]!);
        }
        int sizes = facts.PageSizes.Select(p => (Math.Round(p.Width, 2), Math.Round(p.Height, 2))).Distinct().Count();
        True(sizes < facts.Pages, "x4 has pages of one size");
        Eq(sizes, wmItems.Count, "x4: one watermark picture per page size");
        foreach (var kv in before) Eq(kv.Value, Sha(File.ReadAllBytes(kv.Key)), "source unchanged: " + Path.GetFileName(kv.Key));
        Measurements["x4_worst_mean"] = Math.Round(worst, 4);
    }
}
