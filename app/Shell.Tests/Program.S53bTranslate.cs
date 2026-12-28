using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Translate;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S5.3b (user 2026-11-30, U10 A): the translation Python tests (tests/test_translate_v097.py, v098, v099)
/// ported to Leaf's C# (Dsp.Translate), same inputs and the same checks. The Tk version's fakes become: FakeEngine53b
/// (the engine), FakeSources53b (every page 595 x 842, /Rotate 0, white) and FakePdfEngine411 (the pdf-build stand-in).
/// The Python modules left the repository; each row is in _handoff/S5_3B_PYTHON_MAP.json (leaf_test).</summary>
internal static partial class Program
{
    private static readonly DateTimeOffset Now53b = new(2026, 11, 30, 9, 0, 0, TimeSpan.FromHours(8));

    private static JsonObject Span53b(string text, double size = 10, int flags = 0) =>
        new() { ["text"] = text, ["size"] = size, ["flags"] = flags, ["font"] = "Times" };

    /// <summary>test_translate_v097.tdict: one text block per (bbox, lines, size, flags).</summary>
    private static JsonObject TDict53b(params (double[] Bbox, string[] Lines, double Size, int Flags)[] blocks) => new()
    {
        ["blocks"] = new JsonArray(blocks.Select(b => (JsonNode?)new JsonObject
        {
            ["type"] = 0, ["bbox"] = new JsonArray(b.Bbox.Select(v => (JsonNode?)v).ToArray()),
            ["lines"] = new JsonArray(b.Lines.Select(t => (JsonNode?)new JsonObject { ["spans"] = new JsonArray(Span53b(t, b.Size, b.Flags)) }).ToArray()),
        }).ToArray()),
    };

    private static JsonArray Quad53b(double x0, double y0, double x1, double y1) =>
        new(new JsonArray(x0, y0), new JsonArray(x1, y0), new JsonArray(x1, y1), new JsonArray(x0, y1));

    private static Block Block53b(string id, double[] bbox, string text, string kind, double size, string translation = "", string status = "todo") =>
        new() { Id = id, Bbox = bbox, Text = text, Kind = kind, Size = size, Translation = translation, Status = status };

    private static PageWork Page53b(string id, string label, string path, string kind, int pdfPage, string origin, double width = 0, double height = 0) =>
        new() { PageId = id, Label = label, Path = path, Kind = kind, PdfPage = pdfPage, Origin = origin, Width = width, Height = height };

    /// <summary>test_translate_v097.make_work: two pages, heading + body + a skipped formula each.</summary>
    private static TranslationWork MakeWork53b(string sourcePath = "/x/paper.pdf", string sourceSha = "AB")
    {
        var w = new TranslationWork { Title = "paper", TargetLang = "zh-TW" };
        w.Sources.Add(new(sourcePath, sourceSha));
        foreach (int n in new[] { 1, 2 })
        {
            var pw = Page53b("U" + n, $"第 {n} 頁", sourcePath, "pdf", n - 1, "text_layer", 595, 842);
            pw.Blocks = [Block53b($"p{n}-b0", [50, 40, 300, 60], "Heading " + n, "heading", 14),
                Block53b($"p{n}-b1", [50, 70, 300, 200], $"Body text {n} with 2004 data [7].", "body", 10),
                Block53b($"p{n}-b2", [50, 210, 300, 230], "x = y + 1", "formula", 10, status: "skip")];
            w.Pages.Add(pw);
        }
        return w;
    }

    /// <summary>test_translate_v097.FakeEngine.</summary>
    private sealed class FakeEngine53b(bool badFirst = false) : ITranslateEngine
    {
        public List<(string Text, IReadOnlyList<string>? Issues)> Calls { get; } = [];
        public string Translate(string text, string targetLang, IReadOnlyList<KeyValuePair<string, string>>? glossary, IReadOnlyList<string>? issues)
        {
            Calls.Add((text, issues));
            if (badFirst && issues is null && text.Contains("Body", StringComparison.Ordinal)) return "沒有數字";
            return "譯：" + text;
        }
    }

    private sealed class FixedEngine53b(string answer, List<string> seen) : ITranslateEngine
    {
        public string Translate(string text, string targetLang, IReadOnlyList<KeyValuePair<string, string>>? glossary, IReadOnlyList<string>? issues)
        {
            seen.Add(text);
            return answer;
        }
    }

    private sealed class DownEngine53b : ITranslateEngine
    {
        public string Translate(string text, string targetLang, IReadOnlyList<KeyValuePair<string, string>>? glossary, IReadOnlyList<string>? issues) =>
            throw new ModelEngineException("ENGINE_UNREACHABLE");
    }

    /// <summary>test_translate_v097.FakeSources: every source page is 595 x 842, /Rotate 0, white background.</summary>
    private sealed class FakeSources53b : ITranslateSources
    {
        public (double Width, double Height, int Rotation) Page(string path, int pdfPage) => (595.0, 842.0, 0);
        public double[] Colour(string path, int pdfPage, double[] bbox) => [1.0, 1.0, 1.0];
    }

    /// <summary>test_translate_v097.export: export_translated_pdf with the stand-in builder and sources.</summary>
    private static JsonObject Export53b(TranslationWork w, string output, string layout = PageLayout.Translated,
        Func<PageWork, RgbaImage>? render = null, bool allowGrow = false) =>
        TranslatedPdf.Export(w, output, new FakePdfEngine411(), layout, render, allowGrow, new FakeSources53b());

    /// <summary>test_translate_v097.layout_log: the layout plan of every page.</summary>
    private static TranslatedLayout Layout53b(TranslationWork w, string layout = PageLayout.Translated, Func<PageWork, RgbaImage>? render = null) =>
        TranslatedPdf.Build(w, Enumerable.Range(0, w.Pages.Count).ToList(), layout, render, false, new FakeSources53b());

    private static bool LogHas53b(TranslatedLayout lp, string op, double a, double b) =>
        lp.Log.Any(e => (string)e[0]! == op && e.Count == 3 && Math.Abs(Num53b(e[1]) - a) < 1e-9 && Math.Abs(Num53b(e[2]) - b) < 1e-9);

    /// <summary>A JSON number as a double, whether it was created as an int or a double.</summary>
    private static double Num53b(JsonNode? n) => double.Parse(n!.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);

    private static string Pairs53b(IEnumerable<KeyValuePair<string, string>> pairs) => string.Join(";", pairs.Select(p => p.Key + "=" + p.Value));

    private static int Len53b(string s) => s.EnumerateRunes().Count();

    /// <summary>T302: tests/test_translate_v097.py Paragraphs, Quality and Engine (paragraphs from the text layer and
    /// OCR, the quality checks, the glossary, the localhost-only model client).</summary>
    private static void T302TranslateParagraphs()
    {
        // test_join_lines
        Eq("The transformer model is simple.", Paragraphs.JoinLines(["The trans-", "former model is", " simple. "]), "hyphen joined");
        Eq("局部放電訊號分析", Paragraphs.JoinLines(["局部放電", "訊號分析"]), "CJK lines joined without a space");
        Eq("A- B", Paragraphs.JoinLines(["A-", "B"]), "capital after a hyphen: kept");

        // test_blocks_from_text_dict
        var d = TDict53b(([50, 40, 300, 60], ["1 Introduction"], 14, 16),
            ([50, 70, 300, 120], ["Partial discharge (PD) is", "measured [12]."], 10, 0),
            ([280, 800, 300, 810], ["2 of 12"], 9, 0),
            ([50, 130, 300, 150], ["dx/dt = -yz + ax"], 10, 0),
            ([50, 160, 300, 180], ["Figure 3. Error trace"], 9, 0));
        var b = Paragraphs.BlocksFromTextDict(d, 1);
        Eq("heading,body,skip,formula,caption", string.Join(",", b.Select(x => x.Kind)), "kinds");
        Eq("Partial discharge (PD) is measured [12].", b[1].Text, "body lines joined");
        Eq("todo,todo,skip,skip,todo", string.Join(",", b.Select(x => x.Status)), "statuses");
        Eq("50,40,300,60", S53bNums(b[0].Bbox), "bbox kept");

        // test_blocks_from_ocr
        var ocr = new JsonObject
        {
            ["width"] = 1000, ["height"] = 1400,
            ["blocks"] = new JsonArray(
                new JsonObject { ["text"] = "This study established four", ["box"] = Quad53b(100, 100, 600, 130) },
                new JsonObject { ["text"] = "models of cable joints.", ["box"] = Quad53b(100, 138, 560, 168) },
                new JsonObject { ["text"] = "Results", ["box"] = Quad53b(100, 400, 260, 440) }),
        };
        var ob = Paragraphs.BlocksFromOcr(ocr, 2);
        Eq(2, ob.Count, "two OCR paragraphs");
        Eq("This study established four models of cable joints.", ob[0].Text, "OCR lines joined");
        Eq("100,100,600,168", S53bNums(ob[0].Bbox), "OCR paragraph box");

        // test_checks
        string s = "In 2004, Chen and Lee [30] proposed 3 models; see https://x.org/a.";
        Eq(0, Checks.CheckTranslation(s, "2004 年，Chen 與 Lee [30] 提出 3 個模型；見 https://x.org/a。").Count, "a good translation");
        True(Checks.CheckTranslation(s, "2005 年，Chen 與 Lee [30] 提出 3 個模型 https://x.org/a").Contains("NUMBERS"), "NUMBERS");
        True(Checks.CheckTranslation(s, "2004 年 Chen 與 Lee 提出 3 個模型 https://x.org/a").Contains("CITATIONS"), "CITATIONS");
        True(Checks.CheckTranslation(s, "2004 年 Chen 與 Lee [30] 提出 3 個模型").Contains("URLS"), "URLS");
        Eq("EMPTY", string.Join(",", Checks.CheckTranslation(s, "")), "EMPTY only");
        True(Checks.CheckTranslation(s, s).Contains("UNCHANGED"), "UNCHANGED");
        string longText = "This study evaluated the use of fractal dimensions for extracting features from patterns.";
        True(Checks.CheckTranslation(longText, "This study evaluated fractal dimensions.").Contains("WRONG_LANGUAGE"), "WRONG_LANGUAGE");

        // test_glossary
        var g = Checks.ParseGlossary("partial discharge = 局部放電\n# note\nBPNN: 倒傳遞類神經網路\n");
        Eq("partial discharge=局部放電;BPNN=倒傳遞類神經網路", Pairs53b(g), "glossary parsed");
        Eq("partial discharge=局部放電", Pairs53b(Checks.GlossaryFor("A Partial Discharge test", g)), "glossary terms in the text");

        // test_only_localhost
        foreach (string url in new[] { "https://api.openai.com/v1", "http://192.168.1.5:1234/v1", "ftp://127.0.0.1/v1", "http://evil.com@x/v1" })
            Eq("ENGINE_NOT_LOCAL", Throws<ModelEngineException>(() => new LocalChatEngine(url), "refused " + url).Code, "refused " + url);
        foreach (string url in new[] { "http://127.0.0.1:1234/v1", "http://localhost:8080/v1/", "http://[::1]:11434/v1" })
            _ = new LocalChatEngine(url);

        // test_chat_request_and_reply
        var handler = new Handler411(request => request.RequestUri!.AbsolutePath.EndsWith("/models", StringComparison.Ordinal)
            ? Json411("{\"data\": [{\"id\": \"index-translate-2b\"}]}")
            : Json411("{\"choices\": [{\"message\": {\"content\": \"<think>x</think>局部放電 [12]\"}}]}"));
        var engine = new LocalChatEngine("http://127.0.0.1:1234/v1", "index-translate-2b", 180, handler);
        Eq("index-translate-2b", string.Join(",", engine.Models()), "models");
        Eq("局部放電 [12]", engine.Translate("Partial discharge [12]", "zh-TW", [new("partial discharge", "局部放電")], null), "think tags removed");
        var last = handler.Requests[^1];
        Eq("http://127.0.0.1:1234/v1/chat/completions", last.Url, "chat URL");
        var body = JsonNode.Parse(last.Body)!;
        Eq("index-translate-2b", (string)body["model"]!, "model sent");
        string system = (string)body["messages"]![0]!["content"]!;
        True(system.Contains("Traditional Chinese as used in Taiwan", StringComparison.Ordinal), "zh-TW prompt");
        True(system.Contains("partial discharge = 局部放電", StringComparison.Ordinal), "glossary in the prompt");

        // test_unreachable
        var refused = new Handler411(_ => throw new HttpRequestException("connection refused"));
        Eq("ENGINE_UNREACHABLE", Throws<ModelEngineException>(() => new LocalChatEngine(LocalChatEngine.DefaultEndpoint, "", 180, refused).Models(),
            "unreachable").Code, "connection refused");
    }

    /// <summary>T303: tests/test_translate_v097.py Runner, WorkFile and Wrap (the order of work, retries, cancel, the
    /// work file, paragraph mapping, Markdown / text, wrapping and fitting).</summary>
    private static void T303TranslateRunner()
    {
        // test_order_headings_first_and_current_page_first
        {
            var w = MakeWork53b();
            Eq("p1-b0,p2-b0,p1-b1,p2-b1", string.Join(",", w.BlocksTodo().Select(x => x.Block.Id)), "headings first");
            Eq("p2-b0,p2-b1,p1-b0,p1-b1", string.Join(",", w.BlocksTodo(1).Select(x => x.Block.Id)), "current page first");
        }

        // test_translate_with_retry_and_flags
        {
            var w = MakeWork53b();
            var eng = new FakeEngine53b(badFirst: true);
            Eq((4, 0), Translator.TranslateWork(w, eng), "done, flagged");
            var retried = eng.Calls.Where(c => c.Issues is { Count: > 0 }).ToList();
            True(retried.Count > 0 && retried[0].Issues!.Contains("NUMBERS"), "retried with NUMBERS");
            Eq((4, 4), w.Progress(), "progress");
            True(w.Dirty, "dirty");
            Eq("", w.Pages[0].Blocks[2].Translation, "formula untouched");
        }

        // test_cancel
        {
            var n = new List<Block>();
            var (done, _) = Translator.TranslateWork(MakeWork53b(), new FakeEngine53b(), cancel: () => n.Count >= 1, onBlock: (_, b) => n.Add(b));
            Eq(1, done, "cancelled after one block");
        }

        // test_unreachable_stops
        Throws<ModelEngineException>(() => Translator.TranslateWork(MakeWork53b(), new DownEngine53b()), "an unreachable engine stops the run");

        // test_round_trip_and_changed_sources
        {
            var w = MakeWork53b();
            Translator.TranslateWork(w, new FakeEngine53b());
            w.Glossary = [new("PD", "局部放電")];
            string json = w.ToJson(Now53b);
            var w2 = TranslationWork.FromJson(json);
            Eq(w.Pages[1].Blocks[1].Translation, w2.Pages[1].Blocks[1].Translation, "translation kept");
            Eq("PD=局部放電", Pairs53b(w2.Glossary), "glossary kept");
            Eq(0, w2.ChangedSources(_ => "AB").Count, "unchanged source");
            Eq("/x/paper.pdf", string.Join(",", w2.ChangedSources(_ => "CD")), "changed source");
            True(json.Contains("\"uploaded\": false", StringComparison.Ordinal), "uploaded false");
            Throws<FormatException>(() => TranslationWork.FromJson("{\"schema\": \"other\"}"), "another schema refused");
        }

        // test_paragraph_mapping
        {
            var pw = MakeWork53b().Pages[0];
            True(pw.SetTranslationText("標題\n\n內文 2004 [7]"), "two paragraphs mapped");
            Eq("標題|內文 2004 [7]", string.Join("|", pw.Translatable().Select(b => b.Translation)), "mapped in order");
            True(!pw.SetTranslationText("全部一段"), "one paragraph for two blocks");
            Eq("PARAGRAPHS", string.Join(",", pw.Translatable()[0].Issues), "PARAGRAPHS issue");
        }

        // test_markdown_and_text
        {
            var w = MakeWork53b();
            Translator.TranslateWork(w, new FakeEngine53b());
            string md = w.ToMarkdown(Now53b);
            True(md.Contains("已翻譯 4／4 段", StringComparison.Ordinal), "progress line");
            True(md.Contains("譯：Heading 1", StringComparison.Ordinal), "translated heading");
            True(!md.Contains("x = y + 1", StringComparison.Ordinal), "formula left out");
            True(w.ToText().Contains("【第 2 頁】", StringComparison.Ordinal), "page label in the text");
        }

        // test_wrap_cjk_and_latin
        Eq("局部放電|訊號分析|方法", string.Join("|", PageLayout.Wrap("局部放電訊號分析方法", 40, 10)), "CJK wrapped");
        var lines = PageLayout.Wrap("chaotic system based error trace", 60, 10);
        True(lines.All(l => PageLayout.RoughMeasure(l, 10) <= 60), "Latin lines fit");
        Eq("chaotic system based error trace", string.Join(" ", lines), "Latin words kept");
        True(PageLayout.Wrap("abcdefghij", 20, 10).All(l => PageLayout.RoughMeasure(l, 10) <= 20), "a long word is split");

        // test_fit_shrinks
        var (size, fit) = PageLayout.FitText(string.Concat(Enumerable.Repeat("局部放電", 10)), 100, 30, 12);
        True(size < 12, "shrunk: " + size);
        True(fit.Count * size * PageLayout.LineGap <= 30.01, "fits the height");
        Eq(PageLayout.MinFont, PageLayout.FitText(string.Concat(Enumerable.Repeat("局部放電", 200)), 50, 10, 12).Size, "stops at MIN_FONT");
    }

    /// <summary>T304: tests/test_translate_v097.py LayoutExport (the translated and mirror layouts, a scanned page).</summary>
    private static void T304TranslateLayout()
    {
        // test_translated_and_mirror_with_fake_fitz
        {
            string td = NewDir("t304-export");
            string src = Path.Combine(td, "paper.pdf");
            File.WriteAllText(src, "source");
            var w = MakeWork53b(src, Translator.Sha256File(src));
            Translator.TranslateWork(w, new FakeEngine53b());
            string output = Path.Combine(td, "paper_翻譯.pdf");
            var engine = new FakePdfEngine411();
            var rep = TranslatedPdf.Export(w, output, engine, PageLayout.Translated, null, false, new FakeSources53b());
            Eq((2, 4), ((int)rep["pages"]!, (int)rep["placed"]!), "pages, placed");
            var lp = Layout53b(w);
            True(LogHas53b(lp, "show", 0, 0), "source page shown");
            True(lp.Log.Any(e => (string)e[0]! == "text" && (string)e[2]! == "picture"), "CJK translation drawn as a picture");
            True(lp.Pages.Any(p => p!["Ops"]!.AsArray().Any(op => (string?)op!["Kind"] == "invisible" && ((string?)op["Text"] ?? "").StartsWith('譯'))),
                "invisible text under the picture");
            True(((string)engine.Builds.Single().Plan.Info!["Subject"]!).Contains("not a redaction", StringComparison.Ordinal), "Subject says not a redaction");
            Eq("DESTINATION_EXISTS", Throws<TranslatePdfException>(() => Export53b(w, output), "existing output").Code, "never overwrites");
            string output2 = Path.Combine(td, "paper_對照.pdf");
            Export53b(w, output2, PageLayout.Mirror);
            var mirror = Layout53b(w, PageLayout.Mirror);
            True(LogHas53b(mirror, "show", 0, 0), "mirror: source left");
            True(LogHas53b(mirror, "show", 595, 0), "mirror: source right");
            True(LogHas53b(mirror, "cover", 644.4, 39.4), "mirror: right half covered");
            True(!mirror.Log.Any(e => (string)e[0]! == "cover" && Num53b(e[1]) < 595), "mirror: left half not covered");
            True(!File.Exists(output2 + ".tmp") && !File.Exists(Path.ChangeExtension(output2, null) + ".tmp.pdf"), "no temporary file left");
        }

        // test_scanned_page_uses_ocr_boxes
        {
            var w = new TranslationWork { Title = "scan" };
            var pw = Page53b("S", "第 1 頁", "/x/s.jpg", "image", 0, "ocr", 1000, 1400);
            pw.Blocks = [Block53b("p1-o0", [100, 100, 600, 168], "This study", "body", 30, "本研究", "done")];
            w.Pages.Add(pw);
            RgbaImage Img(PageWork _) => RgbaImage.Filled(1250, 1750, 255, 255, 255);
            var rep = Export53b(w, Path.Combine(NewDir("t304-scan"), "s.pdf"), render: Img);
            Eq(1, (int)rep["placed"]!, "placed");
            double k = 72.0 / 150 * 1250 / 1000;
            double c = Math.Round(100 * k - PageLayout.Pad, 1);
            True(LogHas53b(Layout53b(w, render: Img), "cover", c, c), "cover at the OCR box");
        }
    }

    /// <summary>test_translate_v098.RunOn.make; <paramref name="capital"/> and <paramref name="bigHead"/> are the edits of
    /// test_no_link_for_capital_or_size_change (C# Block.Text cannot be set after creation).</summary>
    private static TranslationWork RunOn53b(bool capital = false)
    {
        var w = new TranslationWork { Title = "a" };
        w.Sources.Add(new("/x/a.pdf", "S"));
        PageWork P(int n, params Block[] blocks)
        {
            var pw = Page53b("U" + n, $"第 {n} 頁", "/x/a.pdf", "pdf", n - 1, "text_layer", 595, 842);
            pw.Blocks = [.. blocks];
            return pw;
        }
        w.Pages.Add(P(1, Block53b("p1-b0", [50, 600, 290, 800], "The signals were measured with an acoustic", "body", 10),
            Block53b("p1-b1", [305, 60, 545, 200], "sensor in the cable joints. The rest follows.", "body", 10),
            Block53b("p1-b2", [305, 210, 545, 300], "Another paragraph ends here and", "body", 10)));
        w.Pages.Add(P(2, Block53b("p2-b0", [50, 60, 290, 120], capital ? "Continues with a capital." : "continues on the next page.", "body", 10),
            Block53b("p2-b1", [50, 130, 290, 200], "New sentence.", "body", 10)));
        return w;
    }

    /// <summary>T305: tests/test_translate_v098.py (run-on paragraphs, free space, pictures, the note package).</summary>
    private static void T305TranslateRunOn()
    {
        // test_link_columns_and_pages
        {
            var w = RunOn53b();
            Eq(2, Translator.LinkContinuations(w), "two links");
            Eq("p1-b1", w.Pages[0].Blocks[0].Cont, "next column");
            Eq("p2-b0", w.Pages[0].Blocks[2].Cont, "next page");
            Eq("", w.Pages[1].Blocks[0].Cont, "ends with '.'");
            Eq("p1-b1,p2-b0", string.Join(",", w.ContinuationTails().Order(StringComparer.Ordinal)), "tails");
            True(!w.BlocksTodo().Any(x => x.Block.Id == "p2-b0"), "a tail is not translated on its own");
        }

        // test_no_link_for_capital_or_size_change
        {
            var w = RunOn53b(capital: true);
            w.Pages[0].Blocks[1].Size = 14;
            Eq(0, Translator.LinkContinuations(w), "no links");
        }

        // test_translated_together_and_split_back
        {
            var w = RunOn53b();
            Translator.LinkContinuations(w);
            var seen = new List<string>();
            const string answer = "訊號以聲射感測器量測，位於電纜接頭中。其餘如下。";
            Translator.TranslateWork(w, new FixedEngine53b(answer, seen));
            True(seen.Contains("The signals were measured with an acoustic sensor in the cable joints. The rest follows."), "translated together");
            string a = w.Pages[0].Blocks[0].Translation, b = w.Pages[0].Blocks[1].Translation;
            True(a.Length > 0 && b.Length > 0, "split back into both");
            Eq(answer, a + b, "nothing lost");
            Eq((5, 5), w.Progress(), "progress");
        }

        // test_split_translation
        {
            var parts = Translator.SplitTranslation("第一句。第二句很長很長很長。第三句。", [10, 20]);
            Eq("第一句。第二句很長很長很長。第三句。", string.Concat(parts), "nothing lost");
            True(parts[0].EndsWith('。'), "split at a sentence end");
            Eq("abc", string.Join("|", Translator.SplitTranslation("abc", [5])), "one part");
            Eq(3, Translator.SplitTranslation("一二三四五六七八九十", [1, 1, 1]).Count, "three parts");
        }

        // test_work_file_keeps_links
        {
            var w = RunOn53b();
            Translator.LinkContinuations(w);
            w.Pages[0].Obstacles = [[300, 400, 500, 500]];
            string json = w.ToJson(Now53b);
            var w2 = TranslationWork.FromJson(json);
            Eq("p1-b1", w2.Pages[0].Blocks[0].Cont, "link kept");
            Eq("300,400,500,500", string.Join(";", w2.Pages[0].Obstacles.Select(S53bNums)), "obstacles kept");
            var old = JsonNode.Parse(json)!.AsObject();
            foreach (var p in old["pages"]!.AsArray())
            {
                p!.AsObject().Remove("obstacles");
                foreach (var blk in p["blocks"]!.AsArray()) blk!.AsObject().Remove("cont");
            }
            Eq("", TranslationWork.FromJson(old.ToJsonString()).Pages[0].Blocks[0].Cont, "a V0.9.7 file has no links");
        }

        // test_expand_down
        Eq("50,100,300,299", S53bNums(PageLayout.ExpandDown([50, 100, 300, 140], [[60, 300, 200, 320]], 842)), "down to the obstacle");
        Eq(S53bNums([50, 100, 300, 842 - PageLayout.BottomMargin]), S53bNums(PageLayout.ExpandDown([50, 100, 300, 140], [[400, 150, 500, 200]], 842)), "beside: to the margin");
        Eq(842 - PageLayout.BottomMargin, PageLayout.ExpandDown([50, 100, 300, 140], [[60, 120, 200, 130]], 842)[3], "above-ish: ignored");
        Eq("0,0,10,900", S53bNums(PageLayout.ExpandDown([0, 0, 10, 900], [], 842)), "already past the page");

        // test_plan_box
        {
            double[] box = [50, 100, 250, 120];
            string text = string.Concat(Enumerable.Repeat("局部放電", 30));
            True(!PageLayout.PlanBox("短句", box, [], 842, 10).Moved, "a short text is kept");
            var moved = PageLayout.PlanBox(text, box, [[50, 400, 250, 420]], 842, 10);
            True(moved.Moved, "a long text is moved");
            True(moved.Box[3] <= 399.0 + PageLayout.Pad, "stops above the obstacle: " + moved.Box[3]);
            True(moved.Size > PageLayout.PlanBox(text, box, [[50, 121, 250, 140]], 842, 10).Size, "more room, larger text");
        }

        // test_pictures_are_obstacles
        {
            var dict = JsonNode.Parse("{\"blocks\": [{\"type\": 1, \"bbox\": [100, 300, 400, 500]}, {\"type\": 1, \"bbox\": [0, 0, 3, 3]}, {\"type\": 0, \"bbox\": [0, 0, 1, 1], \"lines\": []}]}")!.AsObject();
            Eq("100,300,400,500", string.Join(";", Paragraphs.ImageBoxes(dict).Select(S53bNums)), "pictures only, not tiny ones");
        }

        // test_export_reports_moved_blocks
        {
            var w = new TranslationWork { Title = "a" };
            var pw = Page53b("U1", "第 1 頁", "/x/a.pdf", "pdf", 0, "text_layer", 595, 842);
            pw.Blocks = [Block53b("p1-b0", [50, 100, 250, 120], "Short source", "body", 10, string.Concat(Enumerable.Repeat("局部放電", 30)), "done")];
            w.Pages.Add(pw);
            string td = NewDir("t305-moved");
            var rep = Export53b(w, Path.Combine(td, "o.pdf"));
            Eq((1, 0), ((int)rep["placed"]!, (int)rep["moved"]!), "default keeps the layout");
            rep = Export53b(w, Path.Combine(td, "g.pdf"), allowGrow: true);
            Eq((1, 1), ((int)rep["placed"]!, (int)rep["moved"]!), "allow_grow moves it");
        }

        // test_manifest_and_zip
        {
            var w = RunOn53b();
            Translator.LinkContinuations(w);
            w.Pages[0].Blocks[0].Translation = "訊號";
            string td = NewDir("t305-note");
            string output = Path.Combine(td, "a.dspnote.zip");
            var rep = TranslatedPdf.ExportNotePackage(w, output, Now53b, _ => RgbaImage.Filled(2000, 2800, 255, 255, 255));
            Eq((output, 2, 2), ((string)rep["path"]!, (int)rep["pages"]!, (int)rep["images"]!), "path, pages, images");
            JsonNode m;
            using (var z = ZipFile.OpenRead(output))
            {
                Eq("manifest.json,notes.md,pages/p001.png,pages/p002.png", string.Join(",", z.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal)), "zip names");
                using var r = new StreamReader(z.GetEntry("manifest.json")!.Open(), Encoding.UTF8);
                m = JsonNode.Parse(r.ReadToEnd())!;
            }
            Eq("dsp.bilingual-note/1", (string)m["schema"]!, "schema");
            Eq(false, (bool)m["uploaded"]!, "not uploaded");
            var para = m["pages"]![0]!["paragraphs"]![0]!;
            Eq(("The signals", "訊號", "p1-b1"), (((string)para["source"]!)[..11], (string)para["translation"]!, (string)para["continues_into"]!), "paragraph");
            Eq("pdf_points", (string)m["pages"]![0]!["coordinate_space"]!, "coordinate space");
            Eq("1142,1600", string.Join(",", m["pages"]![0]!["image_size"]!.AsArray().Select(x => (int)x!)), "image size");
            Eq("DESTINATION_EXISTS", Throws<TranslatePdfException>(() => TranslatedPdf.ExportNotePackage(w, output, Now53b), "existing package").Code, "never overwrites");
            string output2 = Path.Combine(td, "b.dspnote.zip");
            TranslatedPdf.ExportNotePackage(w, output2, Now53b);
            using (var z = ZipFile.OpenRead(output2))
            {
                using var r = new StreamReader(z.GetEntry("manifest.json")!.Open(), Encoding.UTF8);
                Eq<JsonNode?>(null, JsonNode.Parse(r.ReadToEnd())!["pages"]![0]!["image"], "no renderer: no image");
            }
            True(!Directory.EnumerateFiles(td).Any(f => f.EndsWith(".tmp", StringComparison.Ordinal)), "no temporary file left");
        }
    }

    /// <summary>T306: tests/test_translate_v099.py (line-by-line baselines, the same top-left when scaled, background and
    /// text colours, baselines from the text layer and OCR, the placeholder test, the report).</summary>
    private static void T306TranslateBaselines()
    {
        double[] box = [50.0, 100.0, 290.0, 148.0];
        double[] baseLines = [109.0, 121.0, 133.0, 145.0];

        // test_exact_lines_on_original_baselines
        var plan = PageLayout.Calibrate(string.Concat(Enumerable.Repeat("局部放電", 9)), box, 10, baseLines);
        Eq("exact", plan.Status, "exact");
        Eq(10.0, plan.Size, "size kept");
        Eq(S53bNums(baseLines.Take(plan.Lines.Count)), S53bNums(plan.Baselines), "on the original baselines");

        // test_scaled_keeps_top_left_and_stays_inside
        plan = PageLayout.Calibrate(string.Concat(Enumerable.Repeat("局部放電", 40)), box, 10, baseLines);
        Eq("scaled", plan.Status, "scaled");
        True(plan.Scale < 1, "scale below 1");
        Near(100 + 9 * plan.Scale, plan.Baselines[0], 1, "same top offset, scaled");
        True(plan.Baselines[^1] + PageLayout.Descent * plan.Size <= box[3] + PageLayout.BaselineTol, "stays inside");

        // test_overflow_reported
        plan = PageLayout.Calibrate(string.Concat(Enumerable.Repeat("局部放電", 500)), box, 10, baseLines);
        Eq("overflow", plan.Status, "overflow");
        Eq(PageLayout.MinFont, plan.Size, "MIN_FONT");

        // test_no_baselines_uses_box_top
        Eq("7.8", S53bNums(PageLayout.Calibrate("短", [0, 0, 100, 20], 10).Baselines), "box top");

        // test_heading_single_line
        plan = PageLayout.Calibrate("簡介", [60, 550, 200, 566], 13, [562.5]);
        Eq(("exact", "562.5"), (plan.Status, S53bNums(plan.Baselines)), "heading");

        // test_dominant_background
        var samples = new List<byte>();
        for (int i = 0; i < 90; i++) samples.AddRange([230, 230, 230]);
        for (int i = 0; i < 10; i++) samples.AddRange([0, 0, 0]);
        Eq("0.902,0.902,0.902", S53bNums(PageLayout.DominantColor(samples.ToArray())), "dominant grey");
        Eq("1,1,1", S53bNums(PageLayout.DominantColor([])), "nothing: white");

        // test_text_colour_kept_unless_unreadable
        Eq("0,0,1", S53bNums(PageLayout.TextColor(0x0000FF, [1, 1, 1])), "blue link on white");
        Eq("0,0,0", S53bNums(PageLayout.TextColor(0xEEEEEE, [1, 1, 1])), "too light: black");

        // test_baselines_and_colour_from_dict
        {
            var d = JsonNode.Parse("""
                {"blocks": [{"type": 0, "bbox": [50, 100, 290, 148], "lines": [
                  {"bbox": [50, 100, 290, 112], "spans": [
                    {"text": "Partial discharge", "size": 10, "flags": 0, "font": "T", "color": 3355443, "origin": [50, 109.0]},
                    {"text": " signals", "size": 10, "flags": 0, "font": "T", "color": 3355443, "origin": [120, 109.0]}]},
                  {"bbox": [50, 112, 290, 124], "spans": [
                    {"text": "were measured.", "size": 10, "flags": 0, "font": "T", "color": 255, "origin": [50, 121.0]}]}]}]}
                """)!.AsObject();
            var b = Paragraphs.BlocksFromTextDict(d, 1)[0];
            Eq("109,121", S53bNums(b.Baselines), "baselines");
            Eq(0x333333, b.Color, "colour of the first span");
            var w = new TranslationWork { Title = "a" };
            var pw = Page53b("U", "p", "a.pdf", "pdf", 0, "text_layer");
            pw.Blocks = [b];
            w.Pages.Add(pw);
            Eq("109,121", S53bNums(TranslationWork.FromJson(w.ToJson(Now53b)).Pages[0].Blocks[0].Baselines), "baselines in the work file");
        }

        // test_ocr_baselines
        {
            var ocr = new JsonObject
            {
                ["blocks"] = new JsonArray(new JsonObject { ["text"] = "This study", ["box"] = Quad53b(100, 100, 600, 130) },
                    new JsonObject { ["text"] = "models.", ["box"] = Quad53b(100, 138, 560, 168) }),
            };
            Eq("124.6,162.6", S53bNums(Paragraphs.BlocksFromOcr(ocr, 1)[0].Baselines), "OCR baselines");
        }

        // test_placeholder_lengths_and_copy
        {
            var w = new TranslationWork { Title = "a" };
            var pw = Page53b("U", "p", "a.pdf", "pdf", 0, "text_layer");
            pw.Blocks = [Block53b("b0", [0, 0, 1, 1], new string('x', 100), "body", 10), Block53b("b1", [0, 0, 1, 1], new string('y', 10), "body", 10, "已譯", "done")];
            w.Pages.Add(pw);
            var c = Translator.WithPlaceholders(w);
            Eq(35, Len53b(c.Pages[0].Blocks[0].Translation), "placeholder length");
            Eq("已譯", c.Pages[0].Blocks[1].Translation, "a translation is kept");
            Eq("", w.Pages[0].Blocks[0].Translation, "the real work is untouched");
            True(Translator.PlaceholderTranslation(pw.Blocks[0], "en").StartsWith("layout test", StringComparison.Ordinal), "English placeholder");
        }

        // test_summary_with_fake_fitz
        {
            var w = new TranslationWork { Title = "a" };
            var pw = Page53b("U", "p", "a.pdf", "pdf", 0, "text_layer", 595, 842);
            var b0 = Block53b("b0", [50, 100, 290, 148], "Source", "body", 10, "短譯文", "done");
            b0.Baselines = [109.0, 121.0, 133.0, 145.0];
            var b1 = Block53b("b1", [50, 160, 290, 172], "Source", "body", 10, string.Concat(Enumerable.Repeat("很長", 200)), "done");
            b1.Baselines = [169.0];
            pw.Blocks = [b0, b1];
            w.Pages.Add(pw);
            var rep = Export53b(w, Path.Combine(NewDir("t306-summary"), "o.pdf"));
            Eq((2, 1, 0), ((int)rep["placed"]!, (int)rep["exact"]!, (int)rep["moved"]!), "placed, exact, moved");
            Eq(1, (int)rep["scaled"]! + (int)rep["overflow"]!, "one scaled or overflow");
            Eq("短譯文", (string)Layout53b(w).Log.First(e => (string)e[0]! == "text")[1]!, "first text line");
        }
    }
}
