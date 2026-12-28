using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;

namespace DuplexScanPDF.Collection.Tests;

/// <summary>S4.1 C1-C13 (S4_1_COLLECTION_SPEC 7.1): Dsp.Collection against the reference tools/s41_reference.py makes
/// with the Tk version's own code.
///   --reference &lt;folder&gt;  made by: python tools/s41_reference.py &lt;folder&gt;   (required)
///   --reference42 &lt;folder&gt;  made by: python tools/s42_reference.py &lt;folder&gt;   (S4.2 R1-R11; without it they fail)
///   --reference43 &lt;folder&gt;  made by: python tools/s43_reference.py &lt;folder&gt;   (S4.3a E1-E12; without it they fail)
///   --reference43b &lt;folder&gt; made by: python tools/s43b_reference.py &lt;folder&gt;  (S4.3b W1-W10; without it they fail)
///   --reference43c &lt;folder&gt; made by: python tools/s43c_reference.py &lt;folder&gt;  (S4.3c1 X1-X5; without it they fail)
///   --reference43c2 &lt;folder&gt; made by: python tools/s43c2_reference.py &lt;folder&gt; (S4.3c2 X6-X11; without it they fail)
///   --engine &lt;DspEngine.Worker.exe&gt;   default: engine\bin of the repository
///   --evidence &lt;folder&gt;   results and measurements
///   --only &lt;prefix&gt;       run the tests whose name starts with it
/// Results: PASS, FAIL, BLOCKED (a dependency is missing: not a pass; the exit code stays 0 only when nothing FAILed).
/// The thresholds are fixed (written before the implementation); see the spec before touching one.</summary>
internal static partial class Program
{
    // ---- thresholds (S4_1_COLLECTION_SPEC 7.1) -------------------------------------------------
    private const double PointTolerance = 0.01;      // C3, C4, C7, C10: sizes and positions, in points
    private const double WebpMeanLimit = 1.0;        // C6: mean absolute difference per channel, WebP pixels
    private const double RenderMeanLimit = 6.0;      // C8: the A3 parity rule (A10_LIMIT) on pages rendered at 72 dpi
    private const double ListSecondsLimit = 1.0;     // P1 (spec 7.4): 200 source files listed and expanded
    private const double ExportSlowerLimit = 1.20;   // P2 (spec 7.4): 50 JPEG pages, at most 20% slower than the Tk version

    private sealed class Blocked(string why) : Exception(why);

    /// <summary>S6.83i (I1, the user 2026-12-25): the test needs the old environment (C:\DSPDF: the engine's test PDFs and
    /// certificates the Tk answers were made from), which no longer exists; S6.83i2 gives it new answers.</summary>
    private sealed class OldEnvironment(string why) : Exception("NOT_RUN: 舊環境已不存在（" + why + "），也找不到 S6.83i2 的新答案");

    private static readonly List<(string Name, string Result, string Detail)> Results = [];
    private static readonly Dictionary<string, object?> Measurements = [];
    private static string _ref = "", _src = "", _repo = "", _temp = "";
    private static JsonObject _json = [];
    private static DspEngineWorker _engine = null!;
    private static AlgoHost? _host;
    private static AlgoOps? _algo;

    private static int Main(string[] args)
    {
        if (Arg(args, "--make-s83i2") is { } make) return MakeS83i2(make);          // S6.83i2: made once by hand
        string? reference = Arg(args, "--reference"), evidence = Arg(args, "--evidence"), only = Arg(args, "--only");
        if (reference is null || !File.Exists(Path.Combine(reference, "reference.json")))
        {
            Console.WriteLine("COLLECTION TESTS: no reference (run: python tools/s41_reference.py <folder>, then --reference <folder>)");
            return 2;
        }
        _ref = Path.GetFullPath(reference);
        _src = Path.Combine(_ref, "src");
        _json = JsonNode.Parse(File.ReadAllText(Path.Combine(_ref, "reference.json")))!.AsObject();
        if (Arg(args, "--reference42") is { } reference42 && File.Exists(Path.Combine(reference42, "reference.json")))
        {
            _ref42 = Path.GetFullPath(reference42);
            _src42 = Path.Combine(_ref42, "src");
            _json42 = JsonNode.Parse(File.ReadAllText(Path.Combine(_ref42, "reference.json")))!.AsObject();
        }
        if (Arg(args, "--reference43") is { } reference43 && File.Exists(Path.Combine(reference43, "reference.json")))
        {
            _ref43 = Path.GetFullPath(reference43);
            _src43 = Path.Combine(_ref43, "src");
            _json43 = JsonNode.Parse(File.ReadAllText(Path.Combine(_ref43, "reference.json")))!.AsObject();
        }
        if (Arg(args, "--reference43b") is { } reference43b && File.Exists(Path.Combine(reference43b, "reference.json")))
        {
            _ref43b = Path.GetFullPath(reference43b);
            _json43b = JsonNode.Parse(File.ReadAllText(Path.Combine(_ref43b, "reference.json")))!.AsObject();
        }
        if (Arg(args, "--reference43c") is { } reference43c && File.Exists(Path.Combine(reference43c, "reference.json")))
        {
            _ref43c = Path.GetFullPath(reference43c);
            _src43c = Path.Combine(_ref43c, "src");
            _json43c = JsonNode.Parse(File.ReadAllText(Path.Combine(_ref43c, "reference.json")))!.AsObject();
        }
        if (Arg(args, "--reference43c2") is { } reference43c2 && File.Exists(Path.Combine(reference43c2, "reference.json")))
        {
            _ref43c2 = Path.GetFullPath(reference43c2);
            _json43c2 = JsonNode.Parse(File.ReadAllText(Path.Combine(_ref43c2, "reference.json")))!.AsObject();
        }
        _repo = FindRepo();
        string? freeze = Arg(args, "--freeze-s83i2");
        LoadS83i2(freeze);
        _temp = Path.Combine(Path.GetTempPath(), "LeafStudio-test-pdf-collection-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_temp);
        string worker = Arg(args, "--engine") ?? Path.Combine(_repo, "engine", "bin", EngineLock.WorkerExe);
        try
        {
            _engine = new DspEngineWorker(worker, Path.Combine(_repo, "engine", "engine.lock.json"), NewDir("engine-ws"));
            if (AlgoHost.Locate() is { } cmd)
            {
                // C11 needs Tesseract as a second process in the service's job (see Shell.Tests T25)
                _host = new AlgoHost(cmd, NewDir("algo-ws"), processes: AlgoHost.ProcessesWithOcr);
                _algo = new AlgoOps(_host);
            }
            if (freeze is not null)
            {
                if (_s83.Length == 0) { Console.WriteLine("S6.83i2: no " + Path.Combine(freeze, "src") + " (make it with --make-s83i2 first)"); return 2; }
                FreezeS83i2();
                return 0;
            }
            var tests = new (string Name, Action Body)[]
            {
                ("C1-source-list", C1),
                ("C2-duplex-order", C2),
                ("C3-image-facts", C3),
                ("C4-page-plan", C4),
                ("C5-pixel-items-exact", C5),
                ("C6-webp-pixels", C6),
                ("C7-pdf-pages-and-sizes", C7),
                ("C8-pdf-rendered-pixels", C8),
                ("C9-enhancement-bytes", C9),
                ("C10-ocr-text-layer", C10),
                ("C11-ocr-real", C11),
                ("C12-refusals", C12),
                ("C13-sources-untouched-no-overwrite", C13),
                ("C14-mislabelled-and-damaged-pictures", C14),
                ("info-edge-cases", InfoEdges),
                ("P1-list-200-sources", P1),
                ("P2-export-50-jpeg-pages", P2),
                ("C17-accepted-ocr-layer", C17),
                ("C18-document-ocr-layers", C18),
                ("C19-document-patches", C19),
                ("C20-patch-store", C20),
            };
            foreach (var (name, body) in tests.Concat(WriteTests()).Concat(RepairTests()).Concat(EditTests()).Concat(PdfToolTests()).Concat(PdfToolPerfTests()).Concat(WmHfTests()).Concat(SignTests()))
            {
                if (only is not null && !name.StartsWith(only, StringComparison.OrdinalIgnoreCase)) continue;
                var sw = Stopwatch.StartNew();
                string result = "PASS", detail = $"{sw.Elapsed.TotalSeconds:0.000}s";
                try
                {
                    if (name.StartsWith('R') && _ref42.Length == 0) throw new InvalidOperationException("no S4.2 reference (--reference42 <folder>)");
                    if (name.StartsWith('E') && _ref43.Length == 0) throw new InvalidOperationException("no S4.3a reference (--reference43 <folder>)");
                    if (name.StartsWith('W') && _ref43b.Length == 0) throw new InvalidOperationException("no S4.3b reference (--reference43b <folder>)");
                    if (name.StartsWith('X') && SignTestNames.Contains(name) && _ref43c2.Length == 0) throw new InvalidOperationException("no S4.3c2 reference (--reference43c2 <folder>)");
                    else if (name.StartsWith('X') && !SignTestNames.Contains(name) && _ref43c.Length == 0) throw new InvalidOperationException("no S4.3c reference (--reference43c <folder>)");
                    body();
                    detail = $"{sw.Elapsed.TotalSeconds:0.000}s";
                }
                catch (Blocked b) { result = "BLOCKED"; detail = b.Message; }
                catch (OldEnvironment o) { result = "NOT_RUN"; detail = o.Message; }
                catch (NotImplementedException ex) { result = "FAIL"; detail = "NOT IMPLEMENTED: " + ex.Message; }
                catch (Exception ex) { result = "FAIL"; detail = ex.GetType().Name + ": " + ex.Message + (Environment.GetEnvironmentVariable("DSP_TEST_STACK") == "1" ? " " + ex.StackTrace : ""); }
                Results.Add((name, result, detail));
                Console.WriteLine($"{result} {name}" + (result == "PASS" ? $" ({detail})" : ": " + detail));
            }
        }
        finally
        {
            _host?.Dispose();
            _engine?.Dispose();
            try { Directory.Delete(_temp, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        int failed = Results.Count(r => r.Result == "FAIL"), blocked = Results.Count(r => r.Result == "BLOCKED"), notRun = Results.Count(r => r.Result == "NOT_RUN");
        Console.WriteLine($"COLLECTION TESTS: {Results.Count - failed - blocked - notRun} passed, {failed} failed, {blocked} blocked, {notRun} not run, {Results.Count} total");
        foreach (var r in Results.Where(r => r.Result == "NOT_RUN")) Console.WriteLine($"  not run: {r.Name}");
        foreach (var kv in Measurements.OrderBy(k => k.Key)) Console.WriteLine($"  {kv.Key} = {JsonSerializer.Serialize(kv.Value)}");
        if (evidence is not null)
        {
            Directory.CreateDirectory(evidence);
            File.WriteAllLines(Path.Combine(evidence, "collection_results.txt"), Results.Select(r => $"{r.Result}\t{r.Name}\t{r.Detail}"));
            File.WriteAllText(Path.Combine(evidence, "collection_measurements.json"),
                JsonSerializer.Serialize(Measurements, new JsonSerializerOptions { WriteIndented = true }));
        }
        return failed == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ C1-C3
    /// <summary>C1: supported extensions, natural order, prefix filter, a single file, a missing folder; file name cleaning.</summary>
    private static void C1()
    {
        Eq(string.Join(",", Strings(_json["supported"])), string.Join(",", SourceList.SupportedInputs.Order(StringComparer.Ordinal)), "supported extensions");
        foreach (var c in _json["c1"]!.AsArray())
        {
            string target = (string)c!["target"]!, prefix = (string)c["prefix"]!;
            var got = SourceList.ListSupportedFiles(target.Length == 0 ? _src : Path.Combine(_src, target), prefix);
            Eq(string.Join("|", Strings(c["names"])), string.Join("|", got.Select(Path.GetFileName)), $"list target='{target}' prefix='{prefix}'");
            True(got.All(Path.IsPathFullyQualified), "full paths");
        }
        foreach (var pair in _json["sanitize"]!.AsArray())
            Eq((string)pair![1]!, SourceList.SanitizeFileName((string)pair[0]!), "sanitize '" + (string)pair[0]! + "'");
    }

    /// <summary>C2: duplex order for 0-9 pages, odd counts allowed or refused.</summary>
    private static void C2()
    {
        foreach (var c in _json["c2"]!.AsArray())
        {
            int n = (int)c!["n"]!;
            bool allow = (bool)c["allow_odd"]!;
            var items = Enumerable.Range(0, n).ToList();
            if (c["error"] is not null)
                Eq((string)c["error"]!, Code(() => SourceList.DuplexReorder(items, allow)), $"n={n} allow_odd={allow}");
            else
                Eq(string.Join(",", c["order"]!.AsArray().Select(v => (int)v!)), string.Join(",", SourceList.DuplexReorder(items, allow)), $"n={n} allow_odd={allow}");
        }
    }

    /// <summary>C3: orientation, stored size, page size in points and "placed as is" for every ordinary picture.</summary>
    private static void C3()
    {
        int n = 0;
        foreach (var (name, want) in _json["c3"]!.AsObject())
        {
            if (!(bool)want!["gating"]!) continue;
            var f = ImageFactsReader.Read(Path.Combine(_src, name), _algo);
            Eq($"{(int)want["orientation"]!}|{(int)want["pixels"]![0]!}x{(int)want["pixels"]![1]!}|{(bool)want["jpeg"]!}",
                $"{f.Orientation}|{f.PixelWidth}x{f.PixelHeight}|{f.JpegAsIs}", name + " facts");
            Near((double)want["size"]![0]!, f.WidthPt, name + " width (pt)");
            Near((double)want["size"]![1]!, f.HeightPt, name + " height (pt)");
            n++;
        }
        True(n >= 30, "pictures checked: " + n);
        Measurements["c3_pictures"] = n;
    }

    // ------------------------------------------------------------------ scenarios
    private sealed record Run(JsonObject Ref, IReadOnlyList<PageItem> Items, BuiltPlan? Plan, string? Pdf, ExportResult? Result);
    private static readonly Dictionary<string, Run> Runs = [];

    private static IEnumerable<JsonObject> Scenarios(bool gating = true) =>
        _json["scenarios"]!.AsArray().Select(s => s!.AsObject()).Where(s => s["error"] is null && (bool)s["gating"]! == gating);

    private sealed class FakeOcr : IOcrEngine
    {
        /// <summary>tools/s41_reference.py fake_lines: the same formula (int() truncates).</summary>
        public OcrResult Recognize(byte[] png, string languages)
        {
            Eq("chi_tra+eng", languages, "OCR languages");
            var (w, h) = PngSize(png);
            var lines = new List<OcrLine>();
            for (int k = 0; k < 3; k++)
            {
                int x0 = (int)(w * 0.10), x1 = (int)(w * 0.70), y0 = (int)(h * (0.10 + 0.20 * k)), y1 = y0 + (int)(h * 0.05);
                lines.Add(new OcrLine($"LINE{k} 文字 abc", [x0, x1, x1, x0], [y0, y0, y1, y1], 0.9));
            }
            lines.Add(new OcrLine("   ", [0, 50, 50, 0], [0, 0, 50, 50], 0.9));
            lines.Add(new OcrLine("tiny", [5, 6, 6, 5], [5, 5, 6, 6], 0.9));
            return new OcrResult(w, h, lines);
        }
    }

    private static (int W, int H) PngSize(byte[] png)
    {
        True(png.Length > 24 && png[1] == 'P' && png[2] == 'N' && png[3] == 'G', "the recogniser gets a PNG");
        return ((png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19], (png[20] << 24) | (png[21] << 16) | (png[22] << 8) | png[23]);
    }

    /// <summary>Expand, order, plan and export one reference scenario (once; later tests reuse it).</summary>
    private static Run Do(JsonObject sc, bool export = true)
    {
        string name = (string)sc["name"]!;
        if (Runs.TryGetValue(name, out var done) && (done.Pdf is not null || !export)) return done;
        var files = Strings(sc["files"]).Select(f => Path.Combine(_src, f)).ToList();
        var items = SourceList.ExpandSources(files, _engine);
        Eq(string.Join("|", Strings(sc["labels"])), string.Join("|", items.Select(i => i.Label)), name + " labels");
        Eq(Triples(sc["expanded"]), Triples(items), name + " expanded pages");
        True(items.Select(i => i.Uid).Distinct().Count() == items.Count && items.All(i => i.Uid.Length == 32), name + " uids");
        if ((string)sc["order"]! == "duplex") items = SourceList.DuplexReorder(items, (bool)sc["allow_odd"]!);
        Eq(Triples(sc["ordered"]), Triples(items), name + " page order");
        var options = new ExportOptions((string)sc["quality"]!, (bool)sc["raster_scans"]!, ((string)sc["ocr"]!).Length > 0);
        IOcrEngine? ocr = (string)sc["ocr"]! == "fake" ? new FakeOcr() : null;
        var plan = new PlanBuilder(_engine, _algo, ocr).Build(items, options);
        string? pdf = null;
        ExportResult? result = null;
        if (export)
        {
            pdf = Path.Combine(NewDir("out-" + name), name + ".pdf");
            result = new CollectionExporter(_engine, _algo, ocr).Export(items, options, pdf);
        }
        return Runs[name] = new Run(sc, items, plan, pdf, result);
    }

    private static string Triples(JsonNode? node) =>
        string.Join("|", node!.AsArray().Select(t => $"{(string)t![0]!}:{(string)t[1]!}:{(int)t[2]!}"));

    private static string Triples(IEnumerable<PageItem> items) =>
        string.Join("|", items.Select(i => $"{i.Kind}:{Path.GetFileName(i.Path)}:{i.PdfPage}"));

    private static readonly string[] PageNumbers = ["Item", "Page", "Width", "Height", "Orientation", "PixelWidth", "PixelHeight", "Rotation"];
    private static readonly string[] PageFlags = ["MirrorH", "MirrorV"];

    /// <summary>C4: every page of every plan: which item, PDF page number, size, orientation, pixel size, rotation and
    /// mirroring; and the items' kinds, files and order (a file used twice is one item).</summary>
    private static void C4()
    {
        int pages = 0;
        foreach (var sc in Scenarios())
        {
            string name = (string)sc["name"]!;
            var run = Do(sc, export: false);
            var want = sc["pages"]!.AsArray();
            var got = run.Plan!.Plan.Pages;
            Eq(want.Count, got.Count, name + " page count");
            for (int i = 0; i < want.Count; i++)
            {
                var w = want[i]!.AsObject();
                var g = got[i]!.AsObject();
                foreach (string key in PageNumbers)
                {
                    Eq(w[key] is not null, g[key] is not null, $"{name} page {i} has {key}");
                    if (w[key] is not null) Near(Num(w[key]!), Num(g[key]!), $"{name} page {i} {key}");
                }
                foreach (string key in PageFlags)
                    Eq((bool?)w[key] ?? false, (bool?)g[key] ?? false, $"{name} page {i} {key}");
                Eq(w["Ops"] is JsonArray wo ? wo.Count : 0, g["Ops"] is JsonArray go ? go.Count : 0, $"{name} page {i} operations");
                pages++;
            }
            var wantItems = sc["items"]!.AsArray();
            var gotItems = run.Plan.Plan.Items;
            Eq(wantItems.Count, gotItems.Count, name + " item count");
            for (int i = 0; i < wantItems.Count; i++)
            {
                Eq((string)wantItems[i]!["kind"]!, gotItems[i].Kind, $"{name} item {i} kind");
                string? file = (string?)wantItems[i]!["file"];
                Eq(file, gotItems[i].Path is { } p ? Path.GetFileName(p) : null, $"{name} item {i} file");
                Eq(file is null, gotItems[i].Data is not null, $"{name} item {i} carries data");
            }
            Eq((int)sc["metrics"]!["ocr_pages"]!, run.Plan.Metrics.OcrPages, name + " OCR pages");
            Eq((int)sc["metrics"]!["ocr_lines"]!, run.Plan.Metrics.OcrLines, name + " OCR lines");
        }
        True(pages >= 80, "plan pages checked: " + pages);
        Measurements["c4_pages"] = pages;
    }

    /// <summary>Extension of the source a data item belongs to (the first page that uses it).</summary>
    private static string SourceOf(Run run, int item)
    {
        var pages = run.Plan!.Plan.Pages;
        for (int i = 0; i < pages.Count; i++)
            if ((int?)pages[i]!["Item"] == item) return Path.GetExtension(run.Items[i].Path).ToLowerInvariant();
        return "";
    }

    /// <summary>C5: pixel items (BGR / BGRA) from PNG, BMP, GIF and TIFF: the same bytes as the Tk version's.</summary>
    private static void C5()
    {
        int n = 0;
        foreach (var sc in Scenarios())
        {
            if ((string)sc["quality"]! != "off") continue;
            var run = Do(sc, export: false);
            var want = sc["items"]!.AsArray();
            for (int i = 0; i < want.Count; i++)
            {
                if ((string)want[i]!["kind"]! is not ("bgr" or "bgra") || SourceOf(run, i) == ".webp") continue;
                byte[] data = run.Plan!.Plan.Items[i].Data!;
                Eq((long)want[i]!["length"]!, data.LongLength, $"{sc["name"]} item {i} ({SourceOf(run, i)}) length");
                Eq((string)want[i]!["sha256"]!, Sha(data), $"{sc["name"]} item {i} ({SourceOf(run, i)}) pixels");
                n++;
            }
        }
        True(n >= 20, "pixel items checked: " + n);
        Measurements["c5_items"] = n;
    }

    /// <summary>C6: WebP pixel items: same size, mean absolute difference per channel at most 1.</summary>
    private static void C6()
    {
        var sc = Scenarios().Single(s => (string)s["name"]! == "images_all");
        var run = Do(sc, export: false);
        var want = sc["items"]!.AsArray();
        int n = 0;
        double worst = 0;
        for (int i = 0; i < want.Count; i++)
        {
            if (SourceOf(run, i) != ".webp") continue;
            byte[] expected = File.ReadAllBytes(Path.Combine(_ref, "items", (string)want[i]!["raw"]!));
            byte[] data = run.Plan!.Plan.Items[i].Data!;
            Eq((string)want[i]!["kind"]!, run.Plan.Plan.Items[i].Kind, $"webp item {i} kind");
            Eq(expected.LongLength, data.LongLength, $"webp item {i} length");
            double mean = MeanDiff(expected, data);
            worst = Math.Max(worst, mean);
            True(mean <= WebpMeanLimit, $"webp item {i} mean difference {mean:0.000} > {WebpMeanLimit}");
            n++;
        }
        Eq(2, n, "WebP items (lossless and lossy)");
        Measurements["c6_webp_worst_mean"] = Math.Round(worst, 4);
    }

    /// <summary>C7: the exported PDF: page count and every page size as the Tk version's; the reply's SHA-256 is the file.</summary>
    private static void C7()
    {
        int pages = 0;
        foreach (var sc in Scenarios())
        {
            string name = (string)sc["name"]!;
            var run = Do(sc);
            var want = sc["pdf"]!;
            var facts = _engine.Inspect(run.Pdf!);
            Eq((int)want["pages"]!, facts.Pages, name + " pages");
            Eq(facts.Pages, run.Result!.Pages, name + " reported pages");
            Eq(Sha(File.ReadAllBytes(run.Pdf!)), run.Result.Sha256.ToUpperInvariant(), name + " reported SHA-256");
            for (int i = 0; i < facts.Pages; i++)
            {
                Near((double)want["sizes"]![i]![0]!, facts.PageSizes[i].Width, $"{name} page {i} width");
                Near((double)want["sizes"]![i]![1]!, facts.PageSizes[i].Height, $"{name} page {i} height");
                pages++;
            }
        }
        Measurements["c7_pages"] = pages;
    }

    /// <summary>C8: every page of every exported PDF rendered at 72 dpi next to the Tk version's PDF:
    /// mean absolute difference per channel at most 6 (the A3 parity rule).</summary>
    private static void C8()
    {
        double worst = 0;
        string worstAt = "";
        foreach (var sc in Scenarios())
        {
            string name = (string)sc["name"]!;
            var run = Do(sc);
            string reference = Path.Combine(_ref, ((string)sc["pdf"]!["file"]!).Replace('/', Path.DirectorySeparatorChar));
            var facts = _engine.Inspect(reference);
            for (int i = 0; i < facts.Pages; i++)
            {
                int w = Math.Max(1, (int)Math.Ceiling(facts.PageSizes[i].Width - 0.001)), h = Math.Max(1, (int)Math.Ceiling(facts.PageSizes[i].Height - 0.001));
                double mean = MeanDiff(_engine.Render(reference, i, w, h).Bgra, _engine.Render(run.Pdf!, i, w, h).Bgra);
                if (mean > worst) { worst = mean; worstAt = $"{name} page {i}"; }
                True(mean <= RenderMeanLimit, $"{name} page {i} mean difference {mean:0.000} > {RenderMeanLimit}");
            }
        }
        Measurements["c8_worst_mean"] = Math.Round(worst, 4);
        Measurements["c8_worst_at"] = worstAt;
    }

    /// <summary>C9: image enhancement (light, standard, high; pictures and full-page scans in a PDF):
    /// the JPEG items are byte for byte the Tk version's.</summary>
    private static void C9()
    {
        if (_algo is null) throw new Blocked("BLOCKED_DEPENDENCY: algorithm service not found");
        int n = 0;
        foreach (var sc in Scenarios())
        {
            if ((string)sc["quality"]! == "off") continue;
            var run = Do(sc, export: false);
            var want = sc["items"]!.AsArray();
            for (int i = 0; i < want.Count; i++)
            {
                if ((string)want[i]!["kind"]! != "jpeg" || want[i]!["sha256"] is null) continue;
                Eq((string)want[i]!["sha256"]!, Sha(run.Plan!.Plan.Items[i].Data!), $"{sc["name"]} item {i} enhanced JPEG");
                n++;
            }
        }
        True(n >= 12, "enhanced items checked: " + n);
        Measurements["c9_items"] = n;
    }

    /// <summary>C10: the searchable layer from a fixed fake recogniser: each invisible text's content, position, size
    /// and width; pages that already have text get none; the exported PDF's text is the Tk version's.</summary>
    private static void C10()
    {
        int ops = 0;
        foreach (var sc in Scenarios())
        {
            if ((string)sc["ocr"]! != "fake") continue;
            string name = (string)sc["name"]!;
            var run = Do(sc);
            var want = sc["pages"]!.AsArray();
            var got = run.Plan!.Plan.Pages;
            for (int i = 0; i < want.Count; i++)
            {
                var wo = want[i]!["Ops"] as JsonArray ?? [];
                var go = got[i]!["Ops"] as JsonArray ?? [];
                Eq(wo.Count, go.Count, $"{name} page {i} operations");
                for (int k = 0; k < wo.Count; k++)
                {
                    Eq((string)wo[k]!["Kind"]!, (string?)go[k]!["Kind"], $"{name} page {i} op {k} kind");
                    Eq((string)wo[k]!["Text"]!, (string?)go[k]!["Text"], $"{name} page {i} op {k} text");
                    foreach (string key in new[] { "X", "Y", "Size", "Width" })
                        Near((double)wo[k]![key]!, (double)go[k]![key]!, $"{name} page {i} op {k} {key}");
                    ops++;
                }
            }
            var texts = sc["pdf"]!["text"]!.AsArray();
            for (int i = 0; i < texts.Count; i++)
                Eq(Words((string)texts[i]!), Words(_engine.PageText(run.Pdf!, i)), $"{name} page {i} text in the PDF");
        }
        True(ops >= 24, "invisible text operations checked: " + ops);
        Measurements["c10_ops"] = ops;
    }

    private static string Words(string text) => string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>C11: real Tesseract through the algorithm service on a printed page: the exported PDF's text has the
    /// printed numbers. No service, no Tesseract or no language data: BLOCKED_DEPENDENCY (not a pass).</summary>
    private static void C11()
    {
        if (_algo is null) throw new Blocked("BLOCKED_DEPENDENCY: algorithm service not found");
        var real = _json["ocr_real"]!;
        var items = SourceList.ExpandSources([Path.Combine(_src, (string)real["file"]!)], _engine);
        string pdf = Path.Combine(NewDir("out-ocr-real"), "ocr.pdf");
        ExportResult result;
        try { result = new CollectionExporter(_engine, _algo, new AlgoOcr(_algo)).Export(items, new ExportOptions(SearchableOcr: true), pdf); }
        catch (AlgoException ex) when (ex.Code is "OCR_UNAVAILABLE" or "OCR_LANGUAGE_MISSING" or "ALGO_NOT_INSTALLED" or "ALGO_DEPENDENCY_MISSING")
        {
            True(!File.Exists(pdf), "no output when OCR is unavailable");
            throw new Blocked("BLOCKED_DEPENDENCY: " + ex.Code);
        }
        string text = _engine.PageText(pdf, 0);
        foreach (string word in Strings(real["words"])) True(text.Contains(word), $"'{word}' is searchable; text: {Words(text)}");
        True(result.Metrics.OcrPages == 1 && result.Metrics.OcrLines >= 2, $"metrics {result.Metrics}");
    }

    /// <summary>C12: refusals with the Tk version's codes, at the same step, leaving no output.</summary>
    private static void C12()
    {
        int n = 0;
        foreach (var sc in _json["scenarios"]!.AsArray().Select(s => s!.AsObject()).Where(s => s["error"] is not null))
        {
            string name = (string)sc["name"]!, stage = (string)sc["error"]!["stage"]!, code = (string)sc["error"]!["code"]!;
            var files = Strings(sc["files"]).Select(f => Path.Combine(_src, f)).ToList();
            string dir = NewDir("refuse-" + name), pdf = Path.Combine(dir, "out.pdf");
            IReadOnlyList<PageItem> items = [];
            string expand = Code(() => items = SourceList.ExpandSources(files, _engine));
            Eq(stage == "expand" ? code : "OK", expand, name + " at expand");
            if (stage == "expand") { n++; continue; }
            string order = "OK";
            if ((string)sc["order"]! == "duplex") order = Code(() => items = SourceList.DuplexReorder(items, (bool)sc["allow_odd"]!));
            Eq(stage == "order" ? code : "OK", order, name + " at order");
            if (stage == "order") { n++; continue; }
            Eq(code, Code(() => new CollectionExporter(_engine, _algo).Export(items, new ExportOptions(), pdf)), name + " at export");
            Eq(0, Directory.GetFileSystemEntries(dir).Length, name + ": nothing left in the output folder");
            n++;
        }
        Eq(4, n, "refusal scenarios");
        Eq("NO_SOURCES", Code(() => new CollectionExporter(_engine, _algo).Export([], new ExportOptions(), Path.Combine(NewDir("empty"), "x.pdf"))), "no pages");
        var one = SourceList.ExpandSources([Path.Combine(_src, "plain.png")], _engine);
        Eq("BAD_ROTATION", Code(() => new PlanBuilder(_engine).Build([one[0] with { PageRotation = 45 }], new ExportOptions())), "rotation must be a quarter turn");
        Eq("BAD_ARGUMENT", Code(() => new PlanBuilder(_engine).Build(one, new ExportOptions(Quality: "max"))), "unknown quality");
    }

    /// <summary>C13: every source still has the SHA-256 it had when the reference was made; an existing output is
    /// refused and left alone; free names count up; cancelling leaves nothing.</summary>
    private static void C13()
    {
        foreach (var sc in Scenarios().Take(2)) Do(sc);
        var one = SourceList.ExpandSources([Path.Combine(_src, "plain.png"), Path.Combine(_src, "text3.pdf")], _engine);
        string dir = NewDir("no-overwrite"), pdf = Path.Combine(dir, "合集.pdf");
        Eq(pdf, SourceList.FreeOutputName(pdf), "free name when nothing is there");
        var exporter = new CollectionExporter(_engine, _algo);
        exporter.Export(one, new ExportOptions(), pdf);
        string first = Sha(File.ReadAllBytes(pdf));
        Eq("DESTINATION_EXISTS", Code(() => exporter.Export(one, new ExportOptions(), pdf)), "existing output is refused");
        Eq(first, Sha(File.ReadAllBytes(pdf)), "existing output left alone");
        string second = SourceList.FreeOutputName(pdf);
        Eq("合集 (1).pdf", Path.GetFileName(second), "second name");
        exporter.Export(one, new ExportOptions(), second);
        Eq("合集 (2).pdf", Path.GetFileName(SourceList.FreeOutputName(pdf)), "third name");
        Eq("合集 (1).pdf,合集.pdf", string.Join(",", Directory.GetFiles(dir).Select(Path.GetFileName).Order(StringComparer.Ordinal)), "only the two outputs, no temporary file");

        string cancelDir = NewDir("cancel"), cancelled = Path.Combine(cancelDir, "c.pdf");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        bool threw = false;
        try { exporter.Export(one, new ExportOptions(), cancelled, cancel: cts.Token); }
        catch (OperationCanceledException) { threw = true; }
        True(threw, "a cancelled export throws OperationCanceledException");
        Eq(0, Directory.GetFileSystemEntries(cancelDir).Length, "cancelled export leaves nothing");
        int calls = 0;
        using var midway = new CancellationTokenSource();
        threw = false;
        try { exporter.Export(one, new ExportOptions(), cancelled, (done, total) => { if (++calls == 2) midway.Cancel(); }, midway.Token); }
        catch (OperationCanceledException) { threw = true; }
        True(threw && calls >= 2, $"cancelling from the progress callback stops the export (calls {calls})");
        Eq(0, Directory.GetFileSystemEntries(cancelDir).Length, "export cancelled midway leaves nothing");

        foreach (var (name, want) in _json["sources"]!.AsObject())
            Eq((string)want!, Sha(File.ReadAllBytes(Path.Combine(_src, name))), "source unchanged: " + name);
        Measurements["c13_sources"] = _json["sources"]!.AsObject().Count;
    }

    /// <summary>C14 (added after the Copilot review, 2026-11-16): a picture is what its bytes say, not what its name
    /// says (as Pillow's Image.open); a cut-off file, a header that claims an enormous size or has offsets past the
    /// end is refused with a code. Nothing crashes and no huge buffer is made.</summary>
    private static void C14()
    {
        string dir = NewDir("c14");
        byte[] jpeg = File.ReadAllBytes(Path.Combine(_src, "exif_6.jpg"));
        byte[] png = File.ReadAllBytes(Path.Combine(_src, "dpi_200.png"));
        byte[] bmp = File.ReadAllBytes(Path.Combine(_src, "bmp.bmp"));
        string Put(string name, byte[] data)
        {
            string path = Path.Combine(dir, name);
            File.WriteAllBytes(path, data);
            return path;
        }

        // a JPEG named .png: same facts as the JPEG, placed as it is, with its EXIF orientation
        var asJpeg = ImageFactsReader.Read(Path.Combine(_src, "exif_6.jpg"), _algo);
        var renamed = ImageFactsReader.Read(Put("really_jpeg.png", jpeg), _algo);
        Eq(asJpeg, renamed, "a JPEG named .png has the JPEG's facts");
        True(renamed.JpegAsIs && renamed.Orientation == 6, "placed as is, orientation kept");
        var items = SourceList.ExpandSources([Path.Combine(dir, "really_jpeg.png")], _engine);
        var plan = new PlanBuilder(_engine, _algo).Build(items, new ExportOptions()).Plan;
        Eq("jpeg", plan.Items[0].Kind, "plan item of the renamed JPEG");
        Eq(6, (int)Num(plan.Pages[0]!["Orientation"]!), "orientation in the plan");

        // a PNG named .jpg: the PNG's facts, pixels decoded
        var asPng = ImageFactsReader.Read(Path.Combine(_src, "dpi_200.png"), _algo);
        Eq(asPng, ImageFactsReader.Read(Put("really_png.jpg", png), _algo), "a PNG named .jpg has the PNG's facts");
        var plan2 = new PlanBuilder(_engine, _algo).Build(SourceList.ExpandSources([Path.Combine(dir, "really_png.jpg")], _engine), new ExportOptions()).Plan;
        Eq("bgr", plan2.Items[0].Kind, "plan item of the renamed PNG");
        string pdf = Path.Combine(NewDir("c14-out"), "mixed.pdf");
        var both = SourceList.ExpandSources([Path.Combine(dir, "really_jpeg.png"), Path.Combine(dir, "really_png.jpg")], _engine);
        Eq(2, new CollectionExporter(_engine, _algo).Export(both, new ExportOptions(), pdf).Pages, "both export");

        string Refused(string name, byte[] data)
        {
            var one = SourceList.ExpandSources([Put(name, data)], _engine);
            return Code(() => new PlanBuilder(_engine, _algo).Build(one, new ExportOptions()));
        }

        Eq("IMAGE_DATA_INVALID", Refused("cut.png", png[..(png.Length / 2)]), "a cut-off PNG");
        Eq("IMAGE_DATA_INVALID", Refused("cut.bmp", bmp[..(bmp.Length / 2)]), "a cut-off BMP");
        Eq("IMAGE_DATA_INVALID", Refused("empty.png", []), "an empty file");
        Eq("IMAGE_DATA_INVALID", Refused("text.gif", "not a picture at all"u8.ToArray()), "text named .gif");

        byte[] huge = (byte[])png.Clone();                      // IHDR claims 100,000 x 100,000
        huge[16] = 0; huge[17] = 1; huge[18] = 0x86; huge[19] = 0xA0;
        huge[20] = 0; huge[21] = 1; huge[22] = 0x86; huge[23] = 0xA0;
        long before = GC.GetTotalMemory(forceFullCollection: true);
        string hugeCode = Refused("huge.png", huge);
        True(hugeCode is "IMAGE_PIXEL_LIMIT" or "IMAGE_DATA_INVALID", "a PNG claiming 10,000 M pixels is refused: " + hugeCode);
        True(GC.GetTotalMemory(false) - before < 256L * 1024 * 1024, "no huge buffer was made");

        byte[] negative = (byte[])png.Clone();                  // IHDR width 0x80000000 (negative as a signed number)
        negative[16] = 0x80; negative[17] = 0; negative[18] = 0; negative[19] = 0;
        Eq("IMAGE_DATA_INVALID", Refused("negative.png", negative), "a PNG with a negative width");

        byte[] upside = (byte[])bmp.Clone();                    // BMP height int.MinValue
        upside[22] = 0; upside[23] = 0; upside[24] = 0; upside[25] = 0x80;
        Eq("IMAGE_DATA_INVALID", Refused("minheight.bmp", upside), "a BMP whose height is int.MinValue");

        // a JPEG whose EXIF block points far past the end: the picture still reads (resolution falls back), no crash
        byte[] exif = File.ReadAllBytes(Path.Combine(_src, "exifdpi_200.jpg"));
        int at = IndexOf(exif, "Exif\0\0"u8.ToArray());
        True(at > 0, "test picture has an EXIF block");
        for (int i = at + 10; i < at + 14; i++) exif[i] = 0xFF;  // the first IFD offset
        var broken = ImageFactsReader.Read(Put("exif_offsets.jpg", exif), _algo);
        Eq("360x240", $"{broken.PixelWidth}x{broken.PixelHeight}", "size still read");
        Near(270, broken.WidthPt, "resolution falls back to 96 dpi");
    }

    private static int IndexOf(byte[] data, byte[] pattern)
    {
        for (int i = 0; i + pattern.Length <= data.Length; i++)
            if (data.AsSpan(i, pattern.Length).SequenceEqual(pattern)) return i;
        return -1;
    }

    /// <summary>Not a gate (spec 10): CMYK JPEG, multi-frame GIF, 16-bit PNG. Reports how far the pixels are from the
    /// Tk version's; a crash is still a failure.</summary>
    private static void InfoEdges()
    {
        foreach (var sc in Scenarios(gating: false))
        {
            var run = Do(sc, export: false);
            var want = sc["items"]!.AsArray();
            for (int i = 0; i < want.Count; i++)
            {
                string file = Path.GetFileName(run.Items[i].Path);
                byte[] data = run.Plan!.Plan.Items[i].Data ?? [];
                byte[] expected = want[i]!["raw"] is { } raw ? File.ReadAllBytes(Path.Combine(_ref, "items", (string)raw!)) : [];
                Measurements["edge_" + file] = expected.LongLength == data.LongLength && data.Length > 0
                    ? $"mean difference {MeanDiff(expected, data):0.000}"
                    : $"size differs: {expected.LongLength} vs {data.LongLength} bytes";
            }
        }
    }

    private static double Median5(Action body)
    {
        body();                                  // warm-up, as the reference does
        var times = new List<double>();
        for (int i = 0; i < 5; i++)
        {
            var sw = Stopwatch.StartNew();
            body();
            times.Add(sw.Elapsed.TotalSeconds);
        }
        times.Sort();
        return times[2];
    }

    /// <summary>P1 (spec 7.4): 200 source files listed and expanded into pages in at most 1.0 s (median of 5).</summary>
    private static void P1()
    {
        var perf = _json["perf"]!;
        string folder = Path.Combine(_src, (string)perf["list200_folder"]!);
        int count = 0;
        double s = Median5(() => count = SourceList.ExpandSources(SourceList.ListSupportedFiles(folder), _engine).Count);
        Eq(200, count, "pages listed");
        Measurements["p1_list200_s"] = Math.Round(s, 4);
        Measurements["p1_list200_python_s"] = (double)perf["list200_python_s"]!;
        True(s <= ListSecondsLimit, $"200 sources took {s:0.000} s > {ListSecondsLimit} s");
    }

    /// <summary>P2 (spec 7.4): 50 JPEG pages exported without enhancement or OCR, median of 5, at most 20% slower
    /// than the Tk version measured on the same computer when the reference was made.</summary>
    private static void P2()
    {
        var perf = _json["perf"]!;
        string folder = Path.Combine(_src, (string)perf["export50_folder"]!);
        var items = SourceList.ExpandSources(SourceList.ListSupportedFiles(folder), _engine);
        Eq(50, items.Count, "pages");
        string dir = NewDir("perf");
        int n = 0;
        var exporter = new CollectionExporter(_engine, _algo);
        double s = Median5(() =>
        {
            string pdf = Path.Combine(dir, $"p{++n}.pdf");
            exporter.Export(items, new ExportOptions(), pdf);
            File.Delete(pdf);
        });
        double python = (double)perf["export50_python_s"]!;
        Measurements["p2_export50_s"] = Math.Round(s, 4);
        Measurements["p2_export50_python_s"] = python;
        Measurements["p2_ratio"] = Math.Round(s / python, 3);
        True(s <= python * ExportSlowerLimit, $"50 pages took {s:0.000} s; the Tk version {python:0.000} s (limit x{ExportSlowerLimit})");
    }

    // ------------------------------------------------------------------ helpers
    private static string Code(Action action)
    {
        try { action(); return "OK"; }
        catch (CollectionException ex) { return ex.Code; }
        catch (EngineException ex) { return ex.Code; }
        catch (AlgoException ex) { return ex.Code; }
    }

    private static double MeanDiff(byte[] a, byte[] b)
    {
        if (a.LongLength != b.LongLength || a.Length == 0) return double.MaxValue;
        long sum = 0;
        for (int i = 0; i < a.Length; i++) sum += Math.Abs(a[i] - b[i]);
        return (double)sum / a.Length;
    }

    /// <summary>A JSON number as a double whether it was parsed from text or made in memory from an int
    /// (an in-memory JsonValue of int does not convert to double with a cast).</summary>
    private static double Num(JsonNode node) =>
        double.Parse(node.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture);

    private static string Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
    private static IEnumerable<string> Strings(JsonNode? node) => node!.AsArray().Select(v => (string)v!);

    private static void True(bool condition, string what)
    {
        if (!condition) throw new InvalidOperationException(what);
    }

    private static void Eq<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new InvalidOperationException($"{what}: expected <{expected}>, got <{actual}>");
    }

    private static void Near(double expected, double actual, string what)
    {
        if (!(Math.Abs(expected - actual) <= PointTolerance)) throw new InvalidOperationException($"{what}: expected {expected:0.####}, got {actual:0.####}");
    }

    private static string NewDir(string name)
    {
        string d = Path.Combine(_temp, name);
        Directory.CreateDirectory(d);
        return d;
    }

    private static string? Arg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static string FindRepo()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "engine", "engine.lock.json"))) return d.FullName;
        throw new InvalidOperationException("repository root not found (engine/engine.lock.json)");
    }
}
