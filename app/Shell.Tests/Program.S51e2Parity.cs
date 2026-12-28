using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S5.1e2 (E4 A, E9 A): the C# handwriting commands against the Python service's own answers, made on the spot by
/// tools/s51e2_reference.py in a fresh isolated APPDATA: warm-up, 165 recognitions (the old T123 cases, 112 author-bank
/// glyphs, every mode x scope, every switch, words, limits, bad arguments), remember a glyph and recognise it, imitated-add,
/// and a confirmed line learned and recognised again. Every field must be equal (line tokens are random on both sides).
/// E10 A (user, 2026-11-27): an answer that differs is accepted only when Python run again with a stable shortlist sort
/// changed a shortlist at that step (an exact similarity tie, which numpy's argsort orders its own way) and C# then
/// equals that Python answer exactly.</summary>
internal static partial class Program
{
    private static readonly JsonObject E2Defaults = new()
    {
        ["Mode"] = "single", ["Scope"] = "auto", ["Memory"] = true, ["V799"] = true, ["V7910"] = true, ["Gs01"] = true,
        ["Imitated"] = true, ["Steady"] = true, ["Guides"] = true,
    };

    private static void T217HandwritingParity()
    {
        string folder = Path.Combine(_repo, "tmp", "e2run-parity-" + Guid.NewGuid().ToString("N")[..8]);
        string referenceFolder = Path.Combine(S53aRef("t217"), "reference");
        var reference = JsonNode.Parse(File.ReadAllText(Path.Combine(referenceFolder, "reference.json")))!.AsArray();
        var cases = JsonNode.Parse(File.ReadAllText(Path.Combine(referenceFolder, "cases.json")))!.AsArray();

        string csData = Path.Combine(folder, "cs-appdata");
        Directory.CreateDirectory(csData);
        using var host = new PythonService(FakeAlgoCommand(), NewDir("t217-host"), HandwritingOps.RecognizeTimeout,
            profile: AlgoHost.HandwritingProfile, userData: csData);
        var hw = new HandwritingOps(host);
        var actual = new List<(string Name, JsonNode? Value)>();
        // E3 A (measure: user, 2026-11-27: A): the memory C# handwriting adds to this process, from no cached bank
        // (earlier tests may have built them) to the largest private memory seen after any command
        DuplexScanPDF.Dsp.Handwriting.AuthorBank.ForgetAll();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        using var self = Process.GetCurrentProcess();
        self.Refresh();
        long baseline = self.PrivateMemorySize64, largest = baseline;
        var csClock = Stopwatch.StartNew();
        double slowest = 0;
        void Save(string name, Func<JsonNode?> body)
        {
            var clock = Stopwatch.StartNew();
            JsonNode? value;
            try { value = body(); }
            catch (AlgoException error) { value = new JsonObject { ["code"] = error.Code }; }
            slowest = Math.Max(slowest, clock.Elapsed.TotalSeconds);
            self.Refresh();
            largest = Math.Max(largest, self.PrivateMemorySize64);
            actual.Add((name, value));
        }
        Save("warm", () => new JsonObject { ["bank"] = hw.Warm() });
        foreach (var c in cases)
        {
            var row = c!.AsArray();
            string name = (string)row[0]!;
            var strokes = ParityInk(row[1]!.AsArray());
            var o = (JsonObject)E2Defaults.DeepClone();
            foreach (var (key, value) in row[2]!.AsObject()) o[key] = value?.DeepClone();
            Save(name, () => RecognitionJson(hw.Recognize(strokes, 760, 245, ParityOptions(o))));
        }
        // the same ink as the reference's glyph("Z", seed=41) and word("你好", seed=31), saved by it
        var extra = JsonNode.Parse(File.ReadAllText(Path.Combine(referenceFolder, "extra-ink.json")))!;
        var zInk = ParityInk(extra["z"]!.AsArray());
        var lineInk = ParityInk(extra["line"]!.AsArray());
        Save("remember-glyph", () => new JsonObject { ["saved"] = hw.RememberGlyph(zInk, "Z"), ["learned"] = "" });
        Save("recognized-memory", () => RecognitionJson(hw.Recognize(zInk, 760, 245, new HwOptions())));
        Save("imitated-add", () =>
        {
            var r = hw.AddImitated("你好");
            return new JsonObject { ["added"] = r.Added, ["ready"] = r.Ready, ["own"] = r.Own, ["none"] = r.None };
        });
        string? token = null;
        Save("line-before-learn", () =>
        {
            var r = hw.Recognize(lineInk, 760, 245, new HwOptions(Mode: "line", Scope: "zh-TW"));
            token = r.LineToken;
            return RecognitionJson(r);
        });
        Save("remember-line", () =>
        {
            var (saved, learned) = hw.RememberPhrase("你好", token, lineInk, 760, 245);
            return new JsonObject { ["saved"] = saved, ["learned"] = learned };
        });
        Save("line-after-learn", () => RecognitionJson(hw.Recognize(lineInk, 760, 245, new HwOptions(Mode: "line", Scope: "zh-TW"))));
        csClock.Stop();

        Eq(reference.Count, actual.Count, "every Python answer has a C# answer");
        var differing = new List<int>();
        for (int i = 0; i < reference.Count; i++)
        {
            var pair = reference[i]!.AsArray();
            Eq((string)pair[0]!, actual[i].Name, "answer order");
            if (!SameE2Answer(pair[1], actual[i].Value)) differing.Add(i);
        }
        // E10 A (user, 2026-11-27): an answer may differ from numpy's only through an exact shortlist tie. Python runs
        // again with a stable sort (equal similarity: smaller index first, as C#); the step must be one where that
        // changed a shortlist, and C# must then equal Python exactly. Anything else is a difference.
        var differences = new List<string>();
        var tieAccepted = new List<string>();
        if (differing.Count > 0)
        {
            string stableFolder = Path.Combine(S53aRef("t217"), "stable");
            var stable = JsonNode.Parse(File.ReadAllText(Path.Combine(stableFolder, "reference.json")))!.AsArray();
            var tieSteps = JsonNode.Parse(File.ReadAllText(Path.Combine(stableFolder, "tie-steps.json")))!.AsArray()
                .Select(n => (string)n!).ToHashSet(StringComparer.Ordinal);
            Eq(reference.Count, stable.Count, "stable reference has every answer");
            foreach (int i in differing)
            {
                string name = actual[i].Name;
                var stablePair = stable[i]!.AsArray();
                Eq(name, (string)stablePair[0]!, "stable answer order");
                if (tieSteps.Contains(name) && SameE2Answer(stablePair[1], actual[i].Value)) tieAccepted.Add(name);
                else
                    differences.Add($"{name}: Python {TokenFree(reference[i]![1])?.ToJsonString()} C# {TokenFree(actual[i].Value)?.ToJsonString()}" +
                        $" (stable tie step: {tieSteps.Contains(name)})");
            }
        }
        Measurements["t217_answers"] = actual.Count;
        Measurements["t217_identical"] = actual.Count - differing.Count;
        Measurements["t217_tie_only"] = string.Join(",", tieAccepted);
        Measurements["t217_differences"] = differences.Count;
        Measurements["t217_python_seconds"] = 0.0; // frozen answer; no Python runtime measurement
        Measurements["t217_csharp_seconds"] = Math.Round(csClock.Elapsed.TotalSeconds, 1);
        Measurements["t217_csharp_slowest_command_seconds"] = Math.Round(slowest, 2);
        if (_evidence is not null)
        {
            Directory.CreateDirectory(_evidence);
            File.WriteAllText(Path.Combine(_evidence, "t217-differences.txt"), string.Join("\n", differences) + "\n");
        }
        File.WriteAllText(Path.Combine(folder, "differences.txt"), string.Join("\n", differences) + "\n");
        // E3 A: in-process, under the old service's 1.5 GiB cap
        double growth = (largest - baseline) / 1048576.0;
        Measurements["t217_private_baseline_mib"] = Math.Round(baseline / 1048576.0, 1);
        Measurements["t217_private_growth_mib"] = Math.Round(growth, 1);
        Measurements["t217_peak_working_set_mib"] = Math.Round(self.PeakWorkingSet64 / 1048576.0, 1);   // whole process, for the record
        True(growth < 1536, $"E3: C# handwriting adds under 1.5 GiB (private memory grew {growth:F1} MiB)");
        if (differences.Count > 0)
            throw new InvalidOperationException($"{differences.Count} of {actual.Count} answers differ; first: " +
                string.Join(" || ", differences.Take(3)));
    }

    /// <summary>tools/s51e2_reference.py into folder/name, with its own fresh APPDATA (the memory steps write there);
    /// stable: E10 A's run with stable shortlist sorting and tie-steps.json.</summary>
    private static void RunE2Reference(string folder, string name, bool stable)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("LEAF_TEST_PYTHON") ?? Python())
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = _repo,
        };
        string[] args = stable
            ? [Path.Combine(_repo, "tools", "s51e2_reference.py"), "--stable", Path.Combine(folder, name)]
            : [Path.Combine(_repo, "tools", "s51e2_reference.py"), Path.Combine(folder, name)];
        foreach (string arg in Py413b(args)) start.ArgumentList.Add(arg);
        start.Environment["APPDATA"] = Path.Combine(folder, name + "-appdata");
        start.Environment["LOCALAPPDATA"] = Path.Combine(folder, name + "-localappdata");
        start.Environment["TEMP"] = Path.Combine(folder, name + "-temp");
        start.Environment["TMP"] = start.Environment["TEMP"];
        start.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        start.Environment["OPENBLAS_NUM_THREADS"] = "1";
        start.Environment["PYTHONPATH"] = @"C:\Users\USER\AppData\Roaming\Python\Python312\site-packages";
        foreach (string key in new[] { "APPDATA", "LOCALAPPDATA", "TEMP" }) Directory.CreateDirectory(start.Environment[key]!);
        using var p = Process.Start(start)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        string err = p.StandardError.ReadToEnd();
        if (!p.WaitForExit(1_800_000)) { p.Kill(true); throw new TimeoutException("s51e2_reference.py"); }
        True(p.ExitCode == 0, "s51e2_reference.py ran: " + (stdout.Result + err).Trim());
    }

    private static bool SameE2Answer(JsonNode? expected, JsonNode? actual)
    {
        using var left = JsonDocument.Parse(TokenFree(expected)?.ToJsonString() ?? "null");
        using var right = JsonDocument.Parse(TokenFree(actual)?.ToJsonString() ?? "null");
        return SameS51e1Json(left.RootElement, right.RootElement);
    }

    private static JsonNode? TokenFree(JsonNode? value)
    {
        if (value is not JsonObject o) return value?.DeepClone();
        var copy = (JsonObject)o.DeepClone();
        if (copy.ContainsKey("lineToken")) copy["lineToken"] = copy["lineToken"] is null ? null : "<TOKEN>";
        return copy;
    }

    private static IReadOnlyList<IReadOnlyList<(double X, double Y)>> ParityInk(JsonArray strokes) =>
        strokes.Select(s => (IReadOnlyList<(double X, double Y)>)s!.AsArray().Select(p => ((double)p![0]!, (double)p[1]!)).ToList()).ToList();

    private static HwOptions ParityOptions(JsonObject o) => new(
        (string)o["Mode"]!, (string)o["Scope"]!, (bool)o["Memory"]!, (bool)o["V799"]!, (bool)o["V7910"]!, (bool)o["Gs01"]!,
        (bool)o["Imitated"]!, (bool)o["Steady"]!, (bool)o["Guides"]!);

    private static JsonObject RecognitionJson(HwRecognition r) => new()
    {
        ["engine"] = r.Engine,
        ["candidates"] = new JsonArray(r.Candidates.Select(c => (JsonNode?)new JsonObject
        {
            ["text"] = c.Text, ["source"] = c.Source, ["score"] = c.Score, ["display"] = c.Display, ["display_en"] = c.DisplayEn,
        }).ToArray()),
        ["note"] = r.Note, ["note_en"] = r.NoteEn, ["statusLine"] = r.Status, ["statusLine_en"] = r.StatusEn, ["lineToken"] = r.LineToken,
    };
}
