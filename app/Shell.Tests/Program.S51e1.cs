using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    private static void T209HandwritingMemoryParity()
    {
        DateTime started = DateTime.UtcNow.AddSeconds(-2);
        string pythonRoot = S53aRef("t209"), csharpRoot = NewDir("s51e1-csharp");
        string script = Path.Combine(_repo, "tools", "s51e1_reference.py");
        string data = Path.Combine(csharpRoot, "appdata", DataFolders.Name);
        string work = Path.Combine(csharpRoot, "work");
        Directory.CreateDirectory(data);
        Directory.CreateDirectory(work);
        using var host = new PythonService(null, NewDir("s51e1-unused-service"), profile: AlgoHost.HandwritingProfile,
            userData: Path.Combine(csharpRoot, "appdata"));
        var hw = new HandwritingOps(host);
        var actions = JsonNode.Parse(File.ReadAllText(Path.Combine(pythonRoot, "actions.json")))!.AsArray();
        var references = JsonNode.Parse(S53aText(Path.Combine(pythonRoot, "reference.json")))!.AsArray();
        Eq(actions.Count, references.Count, "same number of handwriting steps");
        for (int i = 0; i < actions.Count; i++)
        {
            var action = actions[i]!.AsObject();
            string op = (string)action["op"]!;
            JsonNode actual;
            try { actual = S51e1Action(hw, action, data, work); }
            catch (AlgoException error) { actual = new JsonObject { ["code"] = error.Code }; }
            var expected = references[i]!["value"]!;
            using (var left = JsonDocument.Parse(expected.ToJsonString()))
            using (var right = JsonDocument.Parse(actual.ToJsonString()))
                True(SameS51e1Json(left.RootElement, right.RootElement),
                    $"handwriting step {i} {op} result: expected {expected.ToJsonString()}, got {actual.ToJsonString()}");
            string inspection = RunS51e1Python(script, ["--inspect", csharpRoot]);
            var expectedFiles = references[i]!["files"]!.DeepClone();
            var actualFiles = JsonNode.Parse(inspection) ?? throw new InvalidDataException("empty inspection");
            NormalizeS51e1Times(actualFiles, started, $"C# step {i}");
            Eq(expectedFiles.ToJsonString(), actualFiles.ToJsonString(), $"handwriting step {i} {op} memory files");
            if (op is "capture_export" or "capture_export_unconfirmed")
            {
                string name = op == "capture_export" ? "capture.json" : "capture-unconfirmed.json";
                string python = File.ReadAllText(Path.Combine(pythonRoot, name), Encoding.UTF8);
                string csharp = File.ReadAllText(Path.Combine(work, name), Encoding.UTF8);
                Eq(NormalizeCaptureTime(python, started, frozen: true), NormalizeCaptureTime(csharp, started),
                    op + " CRLF bytes except time");
            }
        }
        var importAction = new JsonObject { ["op"] = "capture_import", ["canvas"] = new JsonArray(380, 245) };
        JsonNode importedPython = S51e1Action(hw, importAction, data, pythonRoot);
        int importIndex = Enumerable.Range(0, actions.Count).Single(i => (string)actions[i]!["op"]! == "capture_import");
        var referenceImport = references[importIndex]!["value"]!;
        using (var left = JsonDocument.Parse(referenceImport.ToJsonString()))
        using (var right = JsonDocument.Parse(importedPython.ToJsonString()))
            True(SameS51e1Json(left.RootElement, right.RootElement), "Python capture imports in C#");
        JsonNode importedCsharp = S51e1Action(hw, importAction, data, work);
        using (var left = JsonDocument.Parse(referenceImport.ToJsonString()))
        using (var right = JsonDocument.Parse(importedCsharp.ToJsonString()))
            True(SameS51e1Json(left.RootElement, right.RootElement),
                "C# capture matches the frozen Python capture and import result");
        Eq("SOURCE_NOT_FOUND", Code(() => hw.ImportCapture(Path.Combine(work, "missing.json"))),
            "missing user-selected capture returns SOURCE_NOT_FOUND");
        True(host.ProcessId is null && host.SentCommands.Count == 0, "native memory and capture never start Python service");
    }

    private static JsonNode S51e1Action(HandwritingOps hw, JsonObject action, string data, string work)
    {
        string op = (string)action["op"]!;
        switch (op)
        {
            case "status":
            {
                var status = hw.Status();
                return new JsonObject { ["enabled"] = status.Enabled, ["glyphs"] = status.Glyphs,
                    ["phrases"] = status.Phrases, ["steady_input"] = status.SteadyInput,
                    ["handfont_insert"] = status.HandfontInsert };
            }
            case "glyph": return new JsonObject
            {
                ["saved"] = hw.RememberGlyph(BoardInk(action["strokes"]), (string)action["label"]!), ["learned"] = "",
            };
            case "phrase":
            {
                var result = hw.RememberPhrase((string)action["text"]!);
                return new JsonObject { ["saved"] = result.Saved, ["learned"] = result.Learned };
            }
            case "enable": return new JsonObject { ["enabled"] = hw.SetEnabled((bool)action["value"]!) };
            case "clear": return new JsonObject { ["count"] = hw.Clear() };
            case "predict": return new JsonObject { ["matches"] =
                new JsonArray(hw.Predict((string)action["prefix"]!).Select(s => (JsonNode?)JsonValue.Create(s)).ToArray()) };
            case "phrases_clear": return new JsonObject { ["count"] = hw.ClearPhrases() };
            case "setting": return new JsonObject { ["saved"] = hw.SaveSetting((string)action["key"]!, (bool)action["value"]!) };
            case "corrupt_board":
                File.WriteAllBytes(Path.Combine(data, "glyphsense_board_settings.json"), "{bad"u8.ToArray());
                return new JsonObject();
            case "corrupt_settings":
                File.WriteAllBytes(Path.Combine(data, "glyphsense_v79_settings.json"), "{bad"u8.ToArray());
                return new JsonObject();
            case "seed_extras":
                File.WriteAllText(Path.Combine(data, "glyphsense_my_characters.json"),
                    "{\"characters\": \"你\", \"uploaded\": false}", new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(data, "glyphsense_confirmed_templates.json"),
                    "{\"schema\": \"fixture\"}", new UTF8Encoding(false));
                return new JsonObject();
            case "capture_export" or "capture_export_unconfirmed" or "capture_export_bad_canvas" or
                "capture_export_bad_point" or "capture_export_empty":
            {
                string path = Path.Combine(work, op switch
                {
                    "capture_export" => "capture.json", "capture_export_unconfirmed" => "capture-unconfirmed.json",
                    _ => "bad-export.json",
                });
                var canvas = action["canvas"]!.AsArray();
                hw.ExportCapture(BoardInk(action["strokes"]), (int)canvas[0]!, (int)canvas[1]!,
                    (string?)action["label"] ?? "", (bool?)action["confirmed"] ?? false, path);
                return new JsonObject { ["size"] = new FileInfo(path).Length };
            }
            default:
            {
                string path = Path.Combine(work, op switch
                {
                    "capture_invalid_json" => "bad.json", "capture_bad_schema" => "bad-schema.json",
                    "capture_bool_point" => "bool.json", "capture_null_label" => "null-label.json",
                    "capture_oversize" => "large.json", _ => "capture.json",
                });
                if (op == "capture_invalid_json") File.WriteAllBytes(path, "{bad"u8.ToArray());
                if (op == "capture_bad_schema") File.WriteAllText(path, "{\"schema\":\"x\"}");
                if (op == "capture_bool_point") File.WriteAllText(path,
                    "{\"schema\":\"duplexscanpdf.glyphsense.ink-sample.v1\",\"canvas_size\":[760,245],\"strokes\":[[[true,0.5]]]}");
                if (op == "capture_null_label") File.WriteAllText(path,
                    "{\"schema\":\"duplexscanpdf.glyphsense.ink-sample.v1\",\"canvas_size\":[760,245],\"strokes\":[[[0.5,0.5]]],\"label\":null}");
                if (op == "capture_oversize") File.WriteAllBytes(path, new byte[8_000_001]);
                var canvas = action["canvas"]?.AsArray();
                var result = hw.ImportCapture(path, canvas is null ? 760 : (int)canvas[0]!, canvas is null ? 245 : (int)canvas[1]!);
                return new JsonObject
                {
                    ["strokes"] = new JsonArray(result.Strokes.Select(path => (JsonNode?)new JsonArray(path.Select(p =>
                        (JsonNode?)new JsonArray(p.X, p.Y)).ToArray())).ToArray()),
                    ["canvasSize"] = new JsonArray(result.CanvasWidth, result.CanvasHeight),
                    ["label"] = result.Label, ["labelConfirmed"] = result.LabelConfirmed, ["rebased"] = result.Rebased,
                };
            }
        }
    }

    private static string RunS51e1Python(string script, IReadOnlyList<string> args)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("LEAF_TEST_PYTHON") ?? Python())
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        start.ArgumentList.Add("-B");
        start.ArgumentList.Add(script);
        foreach (string arg in args) start.ArgumentList.Add(arg);
        start.Environment["APPDATA"] = Path.Combine(_repo, "tmp", "appdata");
        start.Environment["LOCALAPPDATA"] = Path.Combine(_repo, "tmp", "localappdata");
        start.Environment["TEMP"] = Path.Combine(_repo, "tmp", "temp");
        start.Environment["TMP"] = start.Environment["TEMP"];
        start.Environment["PYTHONPATH"] = @"C:\Users\USER\AppData\Roaming\Python\Python312\site-packages";
        start.Environment["PYTHONIOENCODING"] = "utf-8";
        start.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        using var process = Process.Start(start)!;
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Eq(0, process.ExitCode, "S5.1e1 Python reference: " + error);
        return output;
    }

    private static void NormalizeS51e1Times(JsonNode snapshot, DateTime started, string what)
    {
        foreach (string db in new[] { "glyphsense_v79.sqlite3", "glyphsense_phrases_v797.sqlite3" })
        {
            if (snapshot[db] is not JsonObject details) continue;
            foreach (var row in details["rows"]!.AsArray())
            {
                var fields = row!.AsArray();
                int last = fields.Count - 1;
                string timestamp = (string)fields[last]!;
                True(DateTime.TryParseExact(timestamp, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime time) &&
                    time >= started && time <= DateTime.UtcNow.AddSeconds(2), what + " SQLite UTC timestamp");
                fields[last] = "<TIME>";
            }
        }
    }

    private static string NormalizeCaptureTime(string source, DateTime started, bool frozen = false)
    {
        var match = Regex.Match(source, "\"captured_at_utc\": \"([^\"]+)\"");
        True(match.Success && Regex.IsMatch(match.Groups[1].Value,
            @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{6}\+00:00$") &&
            DateTimeOffset.TryParse(match.Groups[1].Value, CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var time) && (frozen || (time.UtcDateTime >= started &&
            time.UtcDateTime <= DateTime.UtcNow.AddSeconds(2))), "capture UTC timestamp");
        return source.Replace(match.Groups[1].Value, "<TIME>");
    }

    private static bool SameS51e1Json(JsonElement left, JsonElement right)
    {
        if (left.ValueKind == JsonValueKind.Number && right.ValueKind == JsonValueKind.Number)
            return left.GetDouble() == right.GetDouble();
        if (left.ValueKind != right.ValueKind) return false;
        return left.ValueKind switch
        {
            JsonValueKind.Object => left.EnumerateObject().All(p => right.TryGetProperty(p.Name, out var r) &&
                SameS51e1Json(p.Value, r)) && left.EnumerateObject().Count() == right.EnumerateObject().Count(),
            JsonValueKind.Array => left.GetArrayLength() == right.GetArrayLength() &&
                left.EnumerateArray().Zip(right.EnumerateArray()).All(pair => SameS51e1Json(pair.First, pair.Second)),
            JsonValueKind.String => left.GetString() == right.GetString(),
            _ => left.ToString() == right.ToString(),
        };
    }

    /// <summary>S5.1e2 (user, 2026-11-27: A; was E7's recycle test): recognition is C# now, so a memory change no
    /// longer restarts the Python handwriting service (it stays for the handwriting font until S5.1e3). C# remember
    /// then recognize still equals the Python service's own remember then recognize.</summary>
    private static void T210HandwritingNoRecycle()
    {
        IReadOnlyList<string> command = FakeAlgoCommand();
        string nativeData = NewDir("s51e1-native-memory");
        using var host = new PythonService(command, NewDir("s51e1-native-host"), HandwritingOps.RecognizeTimeout,
            profile: AlgoHost.HandwritingProfile, userData: nativeData);
        var hw = new HandwritingOps(host);
        IReadOnlyList<IReadOnlyList<(double X, double Y)>> ink = [[(0.2, 0.2), (0.8, 0.8)]];
        var options = new HwOptions(Scope: "letters", Gs01: false, V799: false, V7910: false);
        host.EnsureStarted();
        int oldPid = host.ProcessId!.Value;
        using var oldWorker = Process.GetProcessById(oldPid);
        _ = hw.Recognize(ink, HandwritingOps.BoardWidth, HandwritingOps.BoardHeight, options);
        _ = hw.Status();
        _ = hw.Predict("Z");
        True(hw.SaveSetting("steady_input", false) == false, "board setting saved natively");
        True(hw.SetEnabled(true), "unchanged memory preference remains enabled");
        Eq(0, hw.ClearPhrases(), "empty phrase memory clears zero rows");
        Eq(0, hw.Clear(), "empty glyph memory clears zero rows");
        string capture = Path.Combine(NewDir("s51e1-no-recycle-capture"), "ink.json");
        hw.ExportCapture(ink, HandwritingOps.BoardWidth, HandwritingOps.BoardHeight, "Z", true, capture);
        _ = hw.ImportCapture(capture);
        True(hw.RememberGlyph(ink, "Z"), "C# glyph memory saved");
        True(hw.SetEnabled(false) == false && hw.SetEnabled(true), "memory switch changed twice");
        Eq(oldPid, host.ProcessId, "memory changes do not restart the Python service");
        True(!oldWorker.HasExited, "the Python service is still running");
        True(!host.SentCommands.Any(c => c is "handwriting" or "handwriting-remember" or "handwriting-memory"),
            "no handwriting recognition or memory command goes to Python");
        JsonObject expected = JsonNode.Parse(File.ReadAllText(Path.Combine(S53aRef("t210"), "answer.json")))!.AsObject();
        True(expected["candidates"]!.AsArray().Any(c => (string?)c!["source"] == "個人已確認筆跡"),
            "Python glyph memory saved");
        var actual = RecognitionJson(hw.Recognize(ink, HandwritingOps.BoardWidth, HandwritingOps.BoardHeight, options));
        True(actual["candidates"]!.AsArray().Any(c => (string?)c!["source"] == "個人已確認筆跡"), "the remembered glyph is a candidate");
        True(SameE2Answer(expected, actual), "C# remember then recognize equals Python remember then recognize: Python " +
            expected.ToJsonString() + " C# " + actual.ToJsonString());
    }

    /// <summary>S5.1e2 (user, 2026-11-27: A): a phrase with a lineToken is handled in C# (no Python command). An unknown
    /// token saves the phrase once and learns nothing; learning a real line is checked against Python by T217.</summary>
    private static void T211HandwritingLineTokenNative()
    {
        string baseFolder = NewDir("s51e1-line-token"), userData = Path.Combine(baseFolder, "appdata");
        IReadOnlyList<string> command = FakeAlgoCommand();
        using var host = new PythonService(command, NewDir("s51e1-line-host"), HandwritingOps.RecognizeTimeout,
            profile: AlgoHost.HandwritingProfile, userData: userData);
        var hw = new HandwritingOps(host);
        var (saved, learned) = hw.RememberPhrase("你好", "unknown-line-token", [[(0.2, 0.2), (0.8, 0.8)]]);
        True(saved && learned == "", "line token phrase saved without a known line analysis");
        Eq(1, hw.Status().Phrases, "line token phrase has one row");
        Eq(0, host.SentCommands.Count, "line token phrase sends no Python command");
        var snapshot = JsonNode.Parse(RunS51e1Python(Path.Combine(_repo, "tools", "s51e1_reference.py"),
            ["--inspect", baseFolder]))!;
        var expected = JsonNode.Parse(File.ReadAllText(Path.Combine(S53aRef("t211"), "inspect.json")))!;
        Eq(expected["glyphsense_phrases_v797.sqlite3"]!["rows"]![0]![1]!.ToString(),
            snapshot["glyphsense_phrases_v797.sqlite3"]!["rows"]![0]![1]!.ToString(),
            "line token phrase uses counter incremented once");
    }
}
