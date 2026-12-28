using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Dsp.Handwriting;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    private static void T218HandFontBits()
    {
        string folder = E2Folder("handfont");
        string bankPath = Path.Combine(_repo, "glyphsense_data", "author_templates_gs01.json");
        var bank = JsonNode.Parse(File.ReadAllText(bankPath))!.AsObject();
        var templates = bank["items"]!.AsArray();
        var chars = templates.Select(it => (string?)it?["char"]).Where(ch => ch is not null).ToHashSet(StringComparer.Ordinal);
        string hanzi = string.Concat(templates.Where(it => (string?)it?["category"] == "hanzi")
            .Select(it => (string)it!["char"]!).Distinct(StringComparer.Ordinal).Take(55));
        True(hanzi.EnumerateRunes().Count() >= 50, "at least 50 template Hanzi");
        string missing1 = Enumerable.Range(0x3400, 0x1000).Select(char.ConvertFromUtf32).First(ch => !chars.Contains(ch));
        string missing2 = Enumerable.Range(0x3400, 0x1000).Select(char.ConvertFromUtf32).First(ch => !chars.Contains(ch) && ch != missing1);
        string missing3 = Enumerable.Range(0x3400, 0x1000).Select(char.ConvertFromUtf32).First(ch => !chars.Contains(ch) && ch != missing1 && ch != missing2);
        string imitatedPath = Path.Combine(folder, "imitated_glyphs_gs04.json");
        var sourceItem = templates.First(it => (string?)it?["category"] == "hanzi")!;
        JsonObject Imitated(string ch)
        {
            var it = (JsonObject)sourceItem.DeepClone();
            it["char"] = ch;
            it["provenance"] = "imitated-from-author";
            return it;
        }
        var imitated = new JsonArray { Imitated(missing1) };
        var imitatedFile = new JsonObject { ["schema"] = "duplexscanpdf.glyphsense.imitated.gs04", ["items"] = imitated };
        File.WriteAllText(imitatedPath, imitatedFile.ToJsonString());

        var requests = new JsonArray();
        void Add(string text, JsonNode? size, JsonNode? pw, JsonNode? ph) =>
            requests.Add(new JsonObject { ["Text"] = text, ["FontSize"] = size, ["PageWidth"] = pw, ["PageHeight"] = ph });
        Add("ABCDEFGHIJKLMNOPQRSTUVWXYZ", 12, 850, 1100);
        Add("abcdefghijklmnopqrstuvwxyz bdfhklt gpqy j i t", 48, 850, 1100);
        Add("0123456789.,;:_-~?!", 6, 1100, 850);
        Add("@#$%^&*()[]{}<>/\\|+=，。、；：？！「」（）", 48, 1100, 850);
        Add("±×÷√∑∞", 12, 850, 1100);
        foreach (string ch in ".,;:_-~?!@#$%^&*()[]{}<>/\\|+=，。、；：？！「」（）±×÷√∑∞".Select(c => c.ToString()))
            Add(ch, 12, 850, 1100);
        Add(hanzi, 12, 850, 1100);
        Add("Hello 世界 123，A+b", 48, 850, 1100);
        Add("A  B   C\nD E", 12, 850, 1100);
        Add(string.Concat(Enumerable.Repeat("The quick brown fox jumps over the lazy dog ", 5))[..220], 48, 850, 1100);
        Add(missing2, 12, 850, 1100);
        Add(missing1, 144, 1100, 850);
        Add("A B C", 144, 120, 1100);
        Add("A B C", 6, 100000, 1);
        Add("", 12, 850, 1100);
        Add(new string('a', 301), 12, 850, 1100);
        Add("A", 5, 850, 1100);
        Add("A", 145, 850, 1100);
        Add("A", JsonValue.Create(12.5), 850, 1100);
        Add("A", JsonValue.Create(true), 850, 1100);
        Add("A", 12, JsonValue.Create(true), 1100);
        Add("A", 12, 850, JsonValue.Create(true));
        Add("A", 12, 0, 1100);
        Add("A", 12, 850, 100001);
        string input = Path.Combine(folder, "input.json"), answer = Path.Combine(S53aRef("t218"), "answer.json");
        File.WriteAllText(input, requests.ToJsonString());
        Eq(File.ReadAllText(Path.Combine(S53aRef("t218"), "input.json")), File.ReadAllText(input), "frozen handfont requests");
        Eq(File.ReadAllText(Path.Combine(S53aRef("t218"), "imitated_glyphs_gs04.json")),
            File.ReadAllText(imitatedPath), "frozen handfont glyph input");
        var expected = JsonNode.Parse(File.ReadAllText(answer))!.AsArray();
        Eq(requests.Count, expected.Count, "Python answer count");

        using var host = HandwritingHost(NewDir("t218-user"));
        var hw = new HandwritingOps(host);
        string? oldImitatedPath = Environment.GetEnvironmentVariable("LEAF_HANDFONT_IMITATED_PATH");
        Environment.SetEnvironmentVariable("LEAF_HANDFONT_IMITATED_PATH", imitatedPath);
        try
        {
            var csTimes = new List<double>();
            var pyTimes = new List<double>();
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < requests.Count; i++)
            {
                var req = requests[i]!;
                var py = expected[i]!;
                pyTimes.Add((double)py["seconds"]!);
                string text = (string)req["Text"]!;
                object Number(JsonNode? node)
                {
                    using var doc = JsonDocument.Parse(node!.ToJsonString());
                    var v = doc.RootElement;
                    return v.ValueKind switch
                    {
                        JsonValueKind.True => true,
                        JsonValueKind.False => false,
                        JsonValueKind.Number when v.TryGetInt32(out int n) => n,
                        JsonValueKind.Number => v.GetDouble(),
                        _ => throw new InvalidOperationException("test number")
                    };
                }
                object size = Number(req["FontSize"]), pw = Number(req["PageWidth"]), ph = Number(req["PageHeight"]);
                var sw = Stopwatch.StartNew();
                if (py["error"] is { } error)
                    Eq((string)error!, Code(() => hw.Font(text, size, pw, ph)), "T218 input " + i + " error");
                else
                {
                    var got = hw.Font(text, size, pw, ph);
                    Eq((string)py["missing"]!, got.Missing, "T218 input " + i + " missing");
                    var strokes = py["strokes"]!.AsArray();
                    Eq(strokes.Count, got.Strokes.Count, "T218 input " + i + " stroke count");
                    static void Bits(double want, double actual, string where)
                    {
                        if (BitConverter.DoubleToInt64Bits(want) != BitConverter.DoubleToInt64Bits(actual))
                            throw new InvalidOperationException(where + ": Python " +
                                BitConverter.DoubleToInt64Bits(want).ToString("X16") + ", C# " +
                                BitConverter.DoubleToInt64Bits(actual).ToString("X16") + ", delta " + (actual - want));
                    }
                    for (int s = 0; s < strokes.Count; s++)
                    {
                        var p = strokes[s]!;
                        var g = got.Strokes[s];
                        string where = $"T218 input {i} stroke {s}";
                        Bits((double)p["x"]!, g.X, where + " x");
                        Bits((double)p["y"]!, g.Y, where + " y");
                        Bits((double)p["w"]!, g.W, where + " w");
                        Bits((double)p["h"]!, g.H, where + " h");
                        var points = p["points"]!.AsArray();
                        Eq(points.Count, g.Points.Count, where + " point count");
                        for (int k = 0; k < points.Count; k++)
                        {
                            Bits((double)points[k]![0]!, g.Points[k].X, where + " point " + k + " x");
                            Bits((double)points[k]![1]!, g.Points[k].Y, where + " point " + k + " y");
                        }
                    }
                }
                csTimes.Add(sw.Elapsed.TotalSeconds);
            }
            imitated.Add(Imitated(missing3));
            File.WriteAllText(imitatedPath, imitatedFile.ToJsonString());
            var added = hw.Font(missing3, 12, 850, 1100);
            Eq("", added.Missing, "F3 sees a changed imitated glyph file");
            True(added.Strokes.Count > 0, "F3 draws the newly added glyph");
            Measurements["t218_python_seconds"] = pyTimes;
            Measurements["t218_csharp_seconds"] = csTimes;
            Measurements["t218_total_s"] = clock.Elapsed.TotalSeconds;
            Measurements["t218_slowest_python_s"] = pyTimes.Max();
            Measurements["t218_slowest_csharp_s"] = csTimes.Max();
        }
        finally
        {
            Environment.SetEnvironmentVariable("LEAF_HANDFONT_IMITATED_PATH", oldImitatedPath);
            HandFont.Forget();
        }
    }
}
