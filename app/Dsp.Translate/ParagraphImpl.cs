using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DuplexScanPDF.Translate;

internal static class ParagraphImpl
{
    private static readonly Regex Cjk = new(@"[\u3040-\u30ff\u3400-\u9fff\uac00-\ud7af\uf900-\ufaff]", RegexOptions.Compiled);
    internal static bool HasCjk(string s) => Cjk.IsMatch(s);
    internal static string JoinLines(IEnumerable<string> lines)
    {
        var result = "";
        foreach (var raw in lines)
        {
            var line = Py.Space(raw);
            if (line.Length == 0) continue;
            if (result.Length == 0) result = line;
            else if (Regex.IsMatch(result, @"[A-Za-z]-$") && line.EnumerateRunes().First() is var first && Py.Lower(first)) result = result[..^1] + line;
            else if (Cjk.IsMatch(result[^1..]) && Cjk.IsMatch(line[..1])) result += line;
            else result += " " + line;
        }
        return result;
    }
    internal static bool LooksLikeFormula(string text)
    {
        var t = text.Replace(" ", "", StringComparison.Ordinal);
        if (t.Length == 0) return false;
        if (Regex.IsMatch(t, @"^\(\d+\)$")) return true;
        int math = t.EnumerateRunes().Count(r => "=+−-*/^_()[]{}<>≤≥∑∫√∂αβγδεθλμσφψωΔΩ·×÷|".Contains(r.ToString(), StringComparison.Ordinal));
        int longest = Regex.Matches(t, "[A-Za-z]+").Select(m => m.Length).DefaultIfEmpty().Max();
        return math >= 2 && Py.Length(t) < 160 && (Py.Letters(t) <= 0.5 * Py.Length(t) || longest <= 3) && !HasCjk(t);
    }
    internal static string Classify(string text, double size, double median, bool bold)
    {
        var t = text.Trim();
        if (t.Length == 0 || Py.Letters(t) == 0) return "skip";
        if (Regex.IsMatch(t, @"^(page\s*)?\d+(\s*(of|/)\s*\d+)?$", RegexOptions.IgnoreCase)) return "skip";
        if (LooksLikeFormula(t)) return "formula";
        if (Regex.IsMatch(t, @"^(references|bibliography|參考文獻)\b", RegexOptions.IgnoreCase)) return "heading";
        bool shortText = Py.Length(t) < 120 && t.Split(". ").Length - 1 < 2;
        if (shortText && (size >= median * 1.15 || (bold && Py.Length(t) < 80))) return "heading";
        if (Regex.IsMatch(t, @"^(fig\.?|figure|table|圖|表)\s*\d", RegexOptions.IgnoreCase)) return "caption";
        return "body";
    }
    internal static JsonObject SpansToDict(JsonObject reply)
    {
        var lines = new Dictionary<int, List<JsonNode>>();
        foreach (var s in Py.Arr(reply["spans"]))
        {
            // Python indexes s['origin'] and s['bbox']: a span without them is an error, not a null (Copilot review A, finding 2)
            if (s is not JsonObject so || so["origin"] is not JsonArray || so["bbox"] is not JsonArray)
                throw new FormatException("text-spans: a span without origin or bbox");
            int line = Py.Int(s!["line"]);
            if (!lines.TryGetValue(line, out var list)) lines[line] = list = [];
            list.Add(s);
        }
        var blocks = new JsonArray();
        foreach (var spans in lines.Values)
        {
            double[] box = [spans.Min(s => Py.Num(s["bbox"]![0])), spans.Min(s => Py.Num(s["bbox"]![1])),
                spans.Max(s => Py.Num(s["bbox"]![2])), spans.Max(s => Py.Num(s["bbox"]![3]))];
            var js = new JsonArray();
            foreach (var s in spans)
                js.Add(new JsonObject { ["text"] = Py.Str(s["text"]), ["font"] = Py.Str(s["font"]), ["size"] = Py.Num(s["size"]),
                    ["color"] = Py.Int(s["color"]), ["flags"] = (Py.Bool(s["bold"]) ? 16 : 0) | (Py.Bool(s["italic"]) ? 2 : 0),
                    ["origin"] = s["origin"]?.DeepClone(), ["bbox"] = s["bbox"]?.DeepClone() });
            if (string.Concat(spans.Select(s => Py.Str(s["text"]))).Trim().Length == 0) continue;
            var lineObj = new JsonObject { ["bbox"] = Py.JArray(box), ["wmode"] = 0, ["dir"] = Py.JArray([1, 0]), ["spans"] = js };
            if (blocks.Count > 0)
            {
                var prev = blocks[^1]!.AsObject(); var pb = Py.Box(prev["bbox"]);
                double height = Math.Max(1, box[3] - box[1]), gap = box[1] - pb[3], overlap = Math.Min(pb[2], box[2]) - Math.Max(pb[0], box[0]);
                if (-0.5 * height <= gap && gap <= 0.4 * height && overlap > 0)
                {
                    prev["lines"]!.AsArray().Add(lineObj);
                    prev["bbox"] = Py.JArray([Math.Min(pb[0], box[0]), Math.Min(pb[1], box[1]), Math.Max(pb[2], box[2]), Math.Max(pb[3], box[3])]);
                    continue;
                }
            }
            blocks.Add(new JsonObject { ["type"] = 0, ["bbox"] = Py.JArray(box), ["lines"] = new JsonArray(lineObj) });
        }
        foreach (var b in Py.Arr(reply["images"])) blocks.Add(new JsonObject { ["type"] = 1, ["bbox"] = Py.JArray(Py.Box(b)) });
        var result = new JsonObject { ["width"] = Py.Num(reply["width"]), ["height"] = Py.Num(reply["height"]), ["blocks"] = blocks };
        return JsonNode.Parse(result.ToJsonString())!.AsObject();
    }
    internal static List<Block> BlocksFromTextDict(JsonObject page, int pageNo)
    {
        var raw = new List<(double[] Box, string Text, double Size, bool Bold, List<double> Baselines, int Color)>();
        foreach (var b in Py.Arr(page["blocks"]))
        {
            if (Py.Int(b?["type"]) != 0) continue;
            var lines = new List<string>(); var sizes = new List<double>(); var bold = new List<bool>(); var baselines = new List<double>(); var colors = new Dictionary<int, int>();
            foreach (var ln in Py.Arr(b?["lines"]))
            {
                var spans = Py.Arr(ln?["spans"]); var txt = string.Concat(spans.Select(s => Py.Str(s?["text"])));
                if (txt.Trim().Length == 0) continue;
                lines.Add(txt);
                var first = spans.FirstOrDefault(s => Py.Str(s?["text"]).Trim().Length > 0) ?? spans.FirstOrDefault();
                double y = first?["origin"] is JsonArray origin && origin.Count > 0
                    ? Py.Round(Py.Num(origin[1]), 2)
                    : Py.Round(Py.Num((ln?["bbox"] ?? b!["bbox"])![3]) - 0.22 * Py.Num(first?["size"], 10), 2);
                if (baselines.Count == 0 || Math.Abs(y - baselines[^1]) > 0.5) baselines.Add(y);
                foreach (var s in spans.Where(s => Py.Str(s?["text"]).Trim().Length > 0))
                {
                    sizes.Add(Py.Num(s?["size"], 10));
                    bold.Add((Py.Int(s?["flags"]) & 16) != 0 || Py.Str(s?["font"]).Contains("bold", StringComparison.OrdinalIgnoreCase));
                    int c = Py.Int(s?["color"]); colors[c] = colors.GetValueOrDefault(c) + Py.Length(Py.Str(s?["text"]));
                }
            }
            if (lines.Count > 0)
                raw.Add((Py.Box(b!["bbox"]).Select(x => Py.Round(x, 2)).ToArray(), JoinLines(lines), Py.Median(sizes), bold.Count > 0 && bold.All(x => x),
                    baselines.Order().ToList(), colors.Count > 0 ? colors.Aggregate((a, c) => c.Value > a.Value ? c : a).Key : 0));
        }
        double median = Py.Median(raw.Select(x => x.Size));
        return raw.Select((r, i) => { string kind = Classify(r.Text, r.Size, median, r.Bold); return new Block { Id = $"p{pageNo}-b{i}", Bbox = r.Box,
            Text = r.Text, Kind = kind, Size = Py.Round(r.Size, 2), Status = kind is "heading" or "body" or "caption" ? "todo" : "skip",
            Baselines = r.Baselines, Color = r.Color }; }).ToList();
    }
    internal static List<double[]> ImageBoxes(JsonObject page, double minSide)
    {
        var result = new List<double[]>();
        foreach (var b in Py.Arr(page["blocks"]))
        {
            if (Py.Int(b?["type"], -1) != 1) continue;
            var box = Py.Box(b?["bbox"]).Select(x => Py.Round(x, 2)).ToArray();
            if (box[2] - box[0] >= minSide && box[3] - box[1] >= minSide) result.Add(box);
        }
        return result;
    }
    internal static List<Block> BlocksFromOcr(JsonObject? ocr, int pageNo)
    {
        var lines = new List<(double X0, double Y0, double X1, double Y1, string Text)>();
        foreach (var b in Py.Arr(ocr?["blocks"]))
        {
            string t = Py.Str(b?["text"]).Trim(); var points = Py.Arr(b?["box"]);
            if (t.Length == 0 || points.Count < 4) continue;
            var xs = points.Select(p => Py.Num(p?[0])).ToArray(); var ys = points.Select(p => Py.Num(p?[1])).ToArray();
            lines.Add((xs.Min(), ys.Min(), xs.Max(), ys.Max(), t));
        }
        var paras = new List<(double[] Box, List<string> Lines, List<double> Heights, List<double> Base)>();
        foreach (var ln in lines.OrderBy(x => x.Y0).ThenBy(x => x.X0))
        {
            double h = Math.Max(1, ln.Y1 - ln.Y0);
            if (paras.Count > 0)
            {
                var p = paras[^1]; double gap = ln.Y0 - p.Box[3]; double overlap = Math.Min(p.Box[2], ln.X1) - Math.Max(p.Box[0], ln.X0);
                if (-0.5 * h <= gap && gap <= 0.9 * h && overlap > 0.3 * Math.Min(ln.X1 - ln.X0, p.Box[2] - p.Box[0]))
                {
                    p.Lines.Add(ln.Text); p.Heights.Add(h); p.Base.Add(ln.Y1 - 0.18 * h);
                    p.Box[0] = Math.Min(p.Box[0], ln.X0); p.Box[2] = Math.Max(p.Box[2], ln.X1); p.Box[3] = Math.Max(p.Box[3], ln.Y1);
                    continue;
                }
            }
            paras.Add(([ln.X0, ln.Y0, ln.X1, ln.Y1], [ln.Text], [h], [ln.Y1 - 0.18 * h]));
        }
        double median = Py.Median(paras.Select(p => Py.Median(p.Heights)));
        return paras.Select((p, i) => { var text = JoinLines(p.Lines); double size = Py.Median(p.Heights); var kind = Classify(text, size, median, false);
            return new Block { Id = $"p{pageNo}-o{i}", Bbox = p.Box.Select(v => Py.Round(v, 1)).ToArray(), Text = text,
                Kind = kind, Size = Py.Round(size, 1), Status = kind is "heading" or "body" or "caption" ? "todo" : "skip",
                Baselines = p.Base.Select(v => Py.Round(v, 1)).ToList() }; }).ToList();
    }
}
