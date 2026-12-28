using System.Reflection;
using System.Text.Json.Nodes;
using DuplexScanPDF.Collection;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S5.3b (user 2026-11-30, U10 A): tests/test_header_footer_a5c.py (header, footer and page numbers) ported to
/// Leaf's C# (Dsp.Collection HeaderFooter, TextOps.HelveticaWidth), same inputs and the same checks. Only the pure
/// planning classes (Placeholders, Ops, Settings); the RealEngine class read the engine's test PDFs and is retired.
/// The Python dsp_core.header_footer left the repository; each row is in _handoff/S5_3B_PYTHON_MAP.json.</summary>
internal static partial class Program
{
    private const double HfW53b = 595.0, HfH53b = 842.0;

    /// <summary>HeaderFooter's private Ascent / Descent (Python HF.ASCENT / HF.DESCENT).</summary>
    private static double HfConst53b(string name) =>
        (double)typeof(HeaderFooter).GetField(name, BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

    /// <summary>test_header_footer_a5c.Images: records each picture line and answers an image operation.</summary>
    private sealed class HfImages53b
    {
        public List<(int Width, int Height, double[] Rect)> Calls { get; } = [];
        public JsonObject Add(byte[] bgra, int width, int height, double[] rect)
        {
            Calls.Add((width, height, rect));
            return new JsonObject { ["Kind"] = "image", ["Rect"] = new JsonArray(rect.Select(v => (JsonNode?)v).ToArray()), ["PixelWidth"] = width, ["PixelHeight"] = height };
        }
    }

    private static HeaderFooterConfig Hf53b(bool enabled, Dictionary<string, string> texts, double size = 10.0, double margin = 28.0,
        bool skipFirst = false, string pages = "all", IReadOnlyList<double>? color = null) => new(enabled, texts, size, margin, skipFirst, pages, color);

    private static JsonArray HfOps53b(HeaderFooterConfig cfg, int page, int total, double w = HfW53b, double h = HfH53b, HfImages53b? images = null) =>
        HeaderFooter.PageOps(cfg, page, total, w, h, (images ?? new HfImages53b()).Add);

    /// <summary>T310: tests/test_header_footer_a5c.py Placeholders, Ops and Settings.</summary>
    private static void T310HeaderFooter()
    {
        double ascent = HfConst53b("Ascent"), descent = HfConst53b("Descent");

        // test_expand
        Eq("3 / 12", HeaderFooter.Expand("{page} / {totalPages}", 3, 12), "page / total");
        Eq("報告.pdf 2026-11-10", HeaderFooter.Expand("{fileName} {date}", 1, 1, "報告.pdf", "2026-11-10"), "file name and date");
        Eq("{x} 77 {}", HeaderFooter.Expand("{x} {page}{page} {}", 7, 9), "other braces stay");

        // test_expand_is_one_pass
        Eq("報告{date}.pdf", HeaderFooter.Expand("{fileName}", 1, 1, "報告{date}.pdf", "2026-11-10"), "a value is not expanded again");
        Eq("{totalPages}|2", HeaderFooter.Expand("{date}|{page}", 2, 3, "", "{totalPages}"), "one pass");

        // test_page_sets_and_skip_first
        string Pages(HeaderFooterConfig c) => string.Join(",", Enumerable.Range(1, 6).Where(p => HeaderFooter.Applies(c, p)));
        var bottom = new Dictionary<string, string> { ["bottom-center"] = "{page}" };
        Eq("1,2,3,4,5,6", Pages(Hf53b(true, bottom)), "every page");
        Eq("3,5", Pages(Hf53b(true, bottom, pages: "odd", skipFirst: true)), "odd, skip the first");
        Eq("2,4,6", Pages(Hf53b(true, bottom, pages: "even")), "even");
        True(!HeaderFooter.Applies(Hf53b(false, bottom), 1), "switched off");
        True(!HeaderFooter.Applies(Hf53b(true, new Dictionary<string, string> { ["bottom-center"] = "   " }), 1), "blank text");

        // test_six_places_ascii
        {
            var cfg = Hf53b(true, HeaderFooter.Positions.ToDictionary(p => p, _ => "P{page}"), size: 10, margin: 30);
            var ops = HfOps53b(cfg, 4, 9);
            Eq(6, ops.Count, "six places");
            True(ops.All(o => (string)o!["Kind"]! == "text" && (string)o["Text"]! == "P4" && Num53b(o["Size"]) == 10), "Helvetica text P4 at 10 pt");
            double w = TextOps.HelveticaWidth("P4", 10);
            var got = HeaderFooter.Positions.Zip(ops).ToDictionary(x => x.First, x => (Math.Round(Num53b(x.Second!["X"]), 3), Math.Round(Num53b(x.Second!["Y"]), 3)));
            double top = Math.Round(30 + 10 * ascent, 3), bot = Math.Round(HfH53b - 30 - 10 * descent, 3);
            Eq((30.0, top), got["top-left"], "top-left");
            Eq((Math.Round((HfW53b - w) / 2, 3), top), got["top-center"], "top-center");
            Eq((Math.Round(HfW53b - 30 - w, 3), top), got["top-right"], "top-right");
            Eq((30.0, bot), got["bottom-left"], "bottom-left");
            Eq((Math.Round(HfW53b - 30 - w, 3), bot), got["bottom-right"], "bottom-right");
            Eq("0,0,0,1", S53bNums(ops[0]!["Color"]!.AsArray().Select(Num53b)), "black");
        }

        // test_footer_descenders_stay_on_the_page
        {
            var op = HfOps53b(Hf53b(true, new() { ["bottom-left"] = "gyp" }, size: 36, margin: 6), 1, 1).Single()!;
            True(Num53b(op["Y"]) + descent * Num53b(op["Size"]) <= HfH53b - 6 + 1e-6, "descenders stay on the page");
        }

        // test_row_places_do_not_overlap
        {
            var cfg = Hf53b(true, new() { ["bottom-left"] = new string('L', 80), ["bottom-center"] = new string('C', 80), ["bottom-right"] = new string('R', 80) }, size: 12, margin: 30);
            var spans = HfOps53b(cfg, 1, 1).Select(o => (X0: Num53b(o!["X"]), X1: Num53b(o["X"]) + TextOps.HelveticaWidth((string)o["Text"]!, Num53b(o["Size"])))).OrderBy(s => s.X0).ToList();
            Eq(3, spans.Count, "three places");
            True(spans[0].X0 >= 30 - 1e-6 && spans[^1].X1 <= HfW53b - 30 + 1e-6, "inside the margins");
            for (int i = 0; i + 1 < spans.Count; i++) True(spans[i].X1 < spans[i + 1].X0, $"place {i} does not overlap the next");
            var alone = HfOps53b(Hf53b(true, new() { ["bottom-center"] = new string('C', 40) }, size: 12, margin: 30), 1, 1).Single()!;
            Near(12, Num53b(alone["Size"]), 7, "a place alone keeps the whole width");
        }

        // test_long_cjk_line_is_not_clipped (the font is msjh.ttc, as the Tk version; Leaf's measure is Skia)
        {
            var images = new HfImages53b();
            string text = new('測', 190);
            var ops = HfOps53b(Hf53b(true, new() { ["top-center"] = text }, size: 36, margin: 28), 1, 1, images: images);
            var hidden = ops.First(o => (string)o!["Kind"]! == "invisible")!;
            var rect = images.Calls[0].Rect;
            True(rect[2] <= HfW53b - 28 + 1, "picture inside the right margin: " + S53bNums(rect));
            True(rect[0] >= 28 - 1, "picture inside the left margin: " + S53bNums(rect));
        }

        // test_skipped_page_has_no_ops
        Eq(0, HfOps53b(Hf53b(true, bottom, skipFirst: true), 1, 3).Count, "skipped first page");

        // test_long_line_is_shrunk_to_the_page
        {
            var op = HfOps53b(Hf53b(true, new() { ["top-center"] = new string('W', 150) }, size: 20, margin: 20), 1, 1).Single()!;
            True(Num53b(op["Size"]) < 20, "shrunk");
            Near(HfW53b - 40, TextOps.HelveticaWidth((string)op["Text"]!, Num53b(op["Size"])), 3, "fills the width");
            Near(20, Num53b(op["X"]), 3, "starts at the margin");
        }

        // test_cjk_is_picture_plus_invisible_text
        {
            var images = new HfImages53b();
            var ops = HfOps53b(Hf53b(true, new() { ["top-right"] = "第 {page} 頁", ["bottom-left"] = "Page {page}" }, size: 12, margin: 24), 2, 5, images: images);
            Eq("image,invisible,text", string.Join(",", ops.Select(o => (string)o!["Kind"]!)), "kinds");
            var hidden = ops[1]!;
            Eq("第 2 頁", (string)hidden["Text"]!, "invisible text");
            Near(24 + 12 * ascent, Num53b(hidden["Y"]), 3, "baseline");
            Near(HfW53b - 24, Num53b(hidden["X"]) + Num53b(hidden["Width"]), 2, "right-aligned");
            var r = ops[0]!["Rect"]!.AsArray().Select(Num53b).ToArray();
            double hx = Num53b(hidden["X"]), hy = Num53b(hidden["Y"]);
            True(hx - 2 <= r[0] && r[0] < r[2] && r[2] <= HfW53b - 24 + 4 && r[1] < hy && hy < r[3] + 4, "picture covers the line: " + S53bNums(r));
            Eq(1, images.Calls.Count, "one picture");
        }

        // test_rotated_page_uses_displayed_size
        {
            var op = HfOps53b(Hf53b(true, new() { ["bottom-right"] = "{page}" }, margin: 20), 1, 1, HfH53b, HfW53b).Single()!;
            Near(HfW53b - 20 - 10 * descent, Num53b(op["Y"]), 7, "landscape baseline");
            Near(HfH53b - 20, Num53b(op["X"]) + TextOps.HelveticaWidth("1", 10), 3, "landscape right edge");
        }

        // test_normalized_limits_and_round_trip
        {
            var cfg = Hf53b(true, new() { ["top-left"] = new string('a', 500), ["nowhere"] = "x", ["bottom-center"] = " " }, size: 99, margin: 1, pages: "weird", color: [2, -1, .5]);
            var n = cfg.Normalized();
            Eq("top-left", string.Join(",", n.Texts.Keys), "known, non-blank places only");
            Eq(HeaderFooter.MaxTemplate, n.Texts["top-left"].Length, "template cut");
            Eq((HeaderFooter.MaxSize, HeaderFooter.MinMargin, "all", "1,0,0.5"), (n.Size, n.Margin, n.Pages, S53bNums(n.Color!)), "limits");
            Eq(HeaderFooter.ToJson(n).ToJsonString(), HeaderFooter.ToJson(HeaderFooter.FromJson(HeaderFooter.ToJson(cfg))).ToJsonString(), "round trip = normalized");
            Eq(HeaderFooter.ToJson(HeaderFooterConfig.Off.Normalized()).ToJsonString(), HeaderFooter.ToJson(HeaderFooter.FromJson(null)).ToJsonString(), "nothing saved = off");
            Eq(10.0, HeaderFooter.FromJson(JsonNode.Parse("{\"size\": \"big\"}")).Size, "a bad size is 10");
        }

        // test_summary
        Eq("頁首頁尾／頁碼：未啟用", HeaderFooter.Summary(HeaderFooterConfig.Off), "off");
        var sum = Hf53b(true, new() { ["bottom-center"] = "{page}", ["top-left"] = "x" }, size: 9, pages: "odd", skipFirst: true);
        Eq("頁首頁尾／頁碼：頁首左、頁尾中（9 pt，只有奇數頁、第一頁不加）", HeaderFooter.Summary(sum), "summary");
        Eq("Header / footer / page numbers: Header left, Footer centre (9 pt, Odd pages only, not on the first page)", HeaderFooter.Summary(sum, english: true), "English summary");
    }
}
