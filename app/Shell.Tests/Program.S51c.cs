using System.Diagnostics;
using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Imaging.Enhance;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    private static void T204FormulaArguments()
    {
        static IEnumerable<JsonObject> ParseItems(string json) =>
            JsonNode.Parse(json)!.AsArray().Select(node => node is null ? null! : node.AsObject());
        void Bad(string json, string what) =>
            Eq("BAD_ARGUMENT", Code(() => FormulaInkInput.Parse(ParseItems(json))), what);
        Eq("BAD_ARGUMENT", Code(() => FormulaInkInput.Parse(null)), "null strokes");
        Bad("[]", "zero strokes");
        var tooMany = new JsonArray();
        for (int i = 0; i < 257; i++) tooMany.Add(JsonNode.Parse("{\"points\":[[0,0]]}"));
        Bad(tooMany.ToJsonString(), "257 strokes");
        Bad("[null]", "null stroke");
        Bad("[{}]", "missing points");
        Bad("[{\"points\":[]}]", "zero points");
        var tooManyPoints = new JsonArray();
        for (int i = 0; i < 5001; i++) tooManyPoints.Add(new JsonArray(0, 0));
        var hugeStroke = new JsonArray(new JsonObject { ["points"] = tooManyPoints });
        Bad(hugeStroke.ToJsonString(), "5001 points");
        Bad("[{\"points\":[[0]]}]", "point with one coordinate");
        Bad("[{\"points\":[[0,0,0,0]]}]", "point with four coordinates");
        Bad("[{\"points\":[[true,0]]}]", "boolean coordinate");
        Bad("[{\"points\":[[0,null]]}]", "null coordinate");
        Bad("[{\"points\":[[0,1e999]]}]", "nonfinite coordinate");
        Bad("[{\"points\":[[0,0,1e999]]}]", "nonfinite pressure");
        foreach (string field in new[] { "x", "y", "w", "h", "stroke_width" })
        {
            Bad("[{\"points\":[[0,0]],\"" + field + "\":true}]", field + " boolean");
            Bad("[{\"points\":[[0,0]],\"" + field + "\":1e999}]", field + " nonfinite");
        }
        var clamped = FormulaInkInput.Parse(ParseItems(
            "[{\"points\":[[0,0]],\"x\":-1,\"y\":2,\"w\":0,\"h\":9,\"stroke_width\":99,\"angle\":-450,\"opacity\":120}]"))[0];
        Eq(0.0, clamped.X, "clamp x"); Eq(1.0, clamped.Y, "clamp y");
        Eq(.006, clamped.W, "clamp w"); Eq(1.5, clamped.H, "clamp h");
        Eq(24.0, clamped.StrokeWidth, "clamp stroke width");
        Eq(270, clamped.Angle, "clamp angle"); Eq(100, clamped.Opacity, "clamp opacity");
        var optional = FormulaInkInput.Parse(ParseItems(
            "[{\"points\":[[0,0]],\"brush\":123,\"stroke\":null,\"stroke_style\":false,\"angle\":\" 90 \",\"opacity\":\" 50 \"}]"))[0];
        Eq("", optional.Brush, "non-text brush remains a non-matching brush");
        Eq(90, optional.Angle, "string angle conversion");
        Eq(50, optional.Opacity, "string opacity conversion");
    }

    private static void T205FormulaRuntime()
    {
        string gates = NewDir("t205-formula-gates");
        string appHost = Path.ChangeExtension(typeof(Program).Assembly.Location, ".exe");
        var stroke = JsonNode.Parse("{\"x\":0.5,\"y\":0.5,\"w\":0.1,\"h\":0.1,\"points\":[[0.1,0.2],[0.8,0.7]]}")!.AsObject();
        using var host = new PythonService(null, NewDir("t205-no-service"));
        var ops = new AlgoOps(host);
        Eq("OCR_UNAVAILABLE", Code(() => ops.FormulaPropose([stroke], tesseractPath: Path.Combine(gates, "missing.exe"))),
            "missing explicit Tesseract");
        Eq(0, host.SentCommands.Count, "missing Tesseract sent no service command");
        True(host.ProcessId is null && host.SessionRoot is null, "missing Tesseract did not start service");
        int stagedBefore = NativeOcrStagedFiles();
        string? previous = Environment.GetEnvironmentVariable("LEAF_FAKE_TESSERACT_GATES");
        Environment.SetEnvironmentVariable("LEAF_FAKE_TESSERACT_GATES", gates);
        try
        {
            File.WriteAllText(Path.Combine(gates, "hold-ocr"), "hold");
            Eq("OCR_FAILED", Code(() => ops.FormulaPropose([stroke], TimeSpan.FromMilliseconds(250), appHost)),
                "overall formula timeout");
            string[] calls = File.ReadAllLines(Path.Combine(gates, "calls.log"));
            Eq(1, calls.Count(c => c.StartsWith("ocr|", StringComparison.Ordinal)), "timeout invokes Tesseract once");
            int pid = int.Parse(calls.Single(c => c.StartsWith("ocr|", StringComparison.Ordinal)).Split('|')[3]);
            Pump(() => !ProcessAlive(pid), 5);
            True(!ProcessAlive(pid), "timed-out formula Tesseract ended");
            Eq(stagedBefore, NativeOcrStagedFiles(), "formula staging cleaned");
            Eq(0, host.SentCommands.Count, "formula sent no service command");
            True(host.ProcessId is null && host.SessionRoot is null, "formula did not start service");
        }
        finally { Environment.SetEnvironmentVariable("LEAF_FAKE_TESSERACT_GATES", previous); }
    }

    private static void T203FormulaPixelParity()
    {
        string folder = TkRefS51c();
        var cases = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "cases.json")))!.AsObject();
        var results = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "formula-results.json")))!.AsObject();
        T203Compare(folder, cases, results);
    }

    /// <summary>S5.1t (T6 A): tools/s51c_reference.py's answers with the Tk formula code (frozen in tests/reference/s51c).</summary>
    private static string TkRefS51c() => TkRef("s51c", folder =>
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("LEAF_TEST_PYTHON") ?? Python())
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
        };
        start.ArgumentList.Add(Path.Combine(_repo, "tools", "s51c_reference.py"));
        start.ArgumentList.Add(folder);
        start.Environment["LEAF_TK_ROOT"] = TkRoot();
        start.Environment["APPDATA"] = Path.Combine(_repo, "tmp", "appdata");
        start.Environment["LOCALAPPDATA"] = Path.Combine(_repo, "tmp", "localappdata");
        start.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        // same lookup as T202: the suite does not set TESSERACT_CMD
        string tesseract = Environment.GetEnvironmentVariable("TESSERACT_CMD")
            ?? @"C:\Program Files\Tesseract-OCR\tesseract.exe";
        start.Environment["TESSERACT_CMD"] = tesseract;
        using (var process = Process.Start(start)!)
        {
            string error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            Eq(0, process.ExitCode, "formula Tk reference: " + error);
        }
    });

    private static void T203Compare(string folder, JsonObject cases, JsonObject results)
    {
        string tesseract = Environment.GetEnvironmentVariable("TESSERACT_CMD")
            ?? @"C:\Program Files\Tesseract-OCR\tesseract.exe";
        using var formulaHost = new PythonService(null, NewDir("formula-no-service"));
        var formulaOps = new AlgoOps(formulaHost);
        foreach (var (name, values) in cases)
        {
            var strokes = values!.AsArray().Select(node =>
            {
                var item = node!.AsObject();
                var points = item["points"]!.AsArray().Select(p => new FormulaRasterPoint(
                    (double)p![0]!, (double)p[1]!, p.AsArray().Count == 3 ? (double)p[2]! : null)).ToArray();
                return new FormulaRasterInk((double)item["x"]!, (double)item["y"]!, (double)item["w"]!,
                    (double)item["h"]!, (int)item["angle"]!, (double)item["stroke_width"]!,
                    (string)item["brush"]!, points);
            }).ToArray();
            for (int strokeIndex = 0; strokeIndex < strokes.Length; strokeIndex++)
            {
                string prefix = name + "-" + strokeIndex;
                var stage = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, prefix + ".stage.json")))!.AsObject();
                int w = (int)stage["w"]!, h = (int)stage["h"]!, sw = (int)stage["sw"]!, scale = (int)stage["scale"]!;
                var high = PillowFormulaRaster.Draw(strokes[strokeIndex], w * scale, h * scale, sw * scale);
                var expectedHigh = File.ReadAllBytes(Path.Combine(folder, prefix + ".high.alpha"));
                Eq(expectedHigh.Length, high.Length, prefix + " high length");
                for (int i = 0; i < high.Length; i++)
                    if (expectedHigh[i] != high[i])
                        Eq(expectedHigh[i], high[i], $"{prefix} 2x alpha ({i % (w * scale)},{i / (w * scale)})");
                var low = scale == 2 ? PillowFormulaRaster.ResizeAlpha(high, w * scale, h * scale, w, h) : high;
                var expectedLow = File.ReadAllBytes(Path.Combine(folder, prefix + ".low.alpha"));
                Eq(expectedLow.Length, low.Length, prefix + " low length");
                for (int i = 0; i < low.Length; i++)
                    if (expectedLow[i] != low[i])
                        Eq(expectedLow[i], low[i], $"{prefix} resized alpha ({i % w},{i / w})");
            }
            var expected = File.ReadAllBytes(Path.Combine(folder, name + ".rgb"));
            if (name.StartsWith("fraction-", StringComparison.Ordinal))
            {
                for (int strokeIndex = 0; strokeIndex < strokes.Length; strokeIndex++)
                {
                    var part = PillowFormulaRaster.Render([strokes[strokeIndex]]);
                    string prefix = name + "-" + strokeIndex;
                    Eq(File.ReadAllText(Path.Combine(folder, prefix + ".size")), $"{part.Width}x{part.Height}", prefix + " size");
                    var partExpected = File.ReadAllBytes(Path.Combine(folder, prefix + ".rgb"));
                    Eq(partExpected.Length, part.Pixels.Length, prefix + " byte count");
                    for (int i = 0; i < partExpected.Length; i++)
                        if (partExpected[i] != part.Pixels[i])
                            Eq(partExpected[i], part.Pixels[i], $"{prefix} RGB pixel ({i / 3 % part.Width},{i / 3 / part.Width}) channel {i % 3}");
                }
            }
            var actual = PillowFormulaRaster.Render(strokes);
            Eq(File.ReadAllText(Path.Combine(folder, name + ".size")), $"{actual.Width}x{actual.Height}", name + " size");
            Eq(expected.Length, actual.Pixels.Length, name + " byte count");
            for (int i = 0; i < expected.Length; i++)
                if (expected[i] != actual.Pixels[i])
                    Eq(expected[i], actual.Pixels[i], $"{name} RGB pixel ({i / 3 % actual.Width},{i / 3 / actual.Width}) channel {i % 3}");
            var prepared = PillowFormulaPrep.Prepare(actual);
            var expectedGray = File.ReadAllBytes(Path.Combine(folder, name + ".gray"));
            var expectedContrast = File.ReadAllBytes(Path.Combine(folder, name + ".contrast"));
            var expectedOcr = File.ReadAllBytes(Path.Combine(folder, name + ".ocr.pixels"));
            Eq(File.ReadAllText(Path.Combine(folder, name + ".ocr.size")),
                $"{prepared.OcrWidth}x{prepared.OcrHeight}", name + " OCR size");
            for (int i = 0; i < expectedGray.Length; i++)
                if (expectedGray[i] != prepared.Gray[i])
                    Eq(expectedGray[i], prepared.Gray[i], $"{name} gray pixel ({i % actual.Width},{i / actual.Width})");
            for (int i = 0; i < expectedContrast.Length; i++)
                if (expectedContrast[i] != prepared.Contrast[i])
                    Eq(expectedContrast[i], prepared.Contrast[i], $"{name} contrast pixel ({i % actual.Width},{i / actual.Width})");
            Eq(expectedOcr.Length, prepared.OcrPixels.Length, name + " OCR pixel count");
            for (int i = 0; i < expectedOcr.Length; i++)
                if (expectedOcr[i] != prepared.OcrPixels[i])
                    Eq(expectedOcr[i], prepared.OcrPixels[i],
                        $"{name} OCR PNG pixel ({i % prepared.OcrWidth},{i / prepared.OcrWidth})");
            Eq((byte)0, prepared.Png[25], name + " PNG grayscale mode");
            True(PillowOcrPng.Resave(prepared.Png).SequenceEqual(prepared.Png), name + " PNG metadata absent");
            var decoded = PillowImageReader.Decode(prepared.Png);
            Eq(prepared.OcrWidth, decoded.Width, name + " PNG width");
            Eq(prepared.OcrHeight, decoded.Height, name + " PNG height");
            for (int i = 0; i < expectedOcr.Length; i++)
                if (expectedOcr[i] != decoded.Pixels[i * 3])
                    Eq(expectedOcr[i], decoded.Pixels[i * 3], $"{name} encoded PNG pixel {i}");
            var trace = new List<FormulaTesseractCall>();
            var ink = FormulaInkInput.Parse(values.AsArray().Select(node => node!.AsObject()));
            var proposal = new NativeFormula(tesseract, trace.Add).Propose(ink, TimeSpan.FromSeconds(120));
            var result = results[name]!.AsObject();
            Eq((string)result["guess"]!, proposal.Guess, name + " guess");
            Eq((bool)result["detected"]!, proposal.Detected, name + " fraction detected");
            var publicProposal = formulaOps.FormulaPropose(values.AsArray().Select(node => node!.AsObject()),
                tesseractPath: tesseract);
            Eq((string)result["guess"]!, publicProposal.Guess, name + " public guess");
            Eq((bool)result["detected"]!, publicProposal.Detected, name + " public fraction detected");
            var calls = result["calls"]!.AsArray();
            Eq(calls.Count, trace.Count, name + " Tesseract call count");
            for (int call = 0; call < trace.Count; call++)
            {
                var expectedCall = calls[call]!.AsObject();
                Eq(string.Join("|", expectedCall["arguments"]!.AsArray().Select(a => (string)a!)),
                    string.Join("|", trace[call].Arguments), $"{name} Tesseract call {call} arguments");
                Eq((string)expectedCall["raw"]!, trace[call].Raw, $"{name} Tesseract call {call} stdout");
                string callPrefix = name + ".call" + call;
                var input = PillowImageReader.Decode(trace[call].Png);
                Eq(File.ReadAllText(Path.Combine(folder, callPrefix + ".size")),
                    $"{input.Width}x{input.Height}", callPrefix + " input size");
                var inputPixels = File.ReadAllBytes(Path.Combine(folder, callPrefix + ".pixels"));
                for (int i = 0; i < inputPixels.Length; i++)
                    if (inputPixels[i] != input.Pixels[i * 3])
                        Eq(inputPixels[i], input.Pixels[i * 3],
                            $"{callPrefix} input pixel ({i % input.Width},{i / input.Width})");
            }
        }
        Eq(0, formulaHost.SentCommands.Count, "formula never sent a service command");
        True(formulaHost.ProcessId is null && formulaHost.SessionRoot is null, "formula service never started");
    }
}
