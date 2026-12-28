using System.Text.RegularExpressions;

namespace DuplexScanPDF.Translate;

internal static class CheckImpl
{
    private static readonly Regex Num = new(@"\d+(?:[.,]\d+)*");
    private static readonly Regex Cite = new(@"\[\s*\d+(?:\s*[,–\-]\s*\d+)*\s*\]");
    private static readonly Regex Url = new(@"(?:https?://|www\.)\S+|[\w.+-]+@[\w-]+\.[\w.]+");
    internal static List<string> CheckTranslation(string source, string? target, string lang)
    {
        string s = source.Trim(), t = (target ?? "").Trim(); var issues = new List<string>();
        if (t.Length == 0) return ["EMPTY"];
        if (Py.Letters(s) > 12 && Py.Space(s) == Py.Space(t)) issues.Add("UNCHANGED");
        var numsS = Num.Matches(s).Select(x => x.Value.Replace(",", "", StringComparison.Ordinal)).GroupBy(x => x).ToDictionary(x => x.Key, x => x.Count());
        var numsT = Num.Matches(t).Select(x => x.Value.Replace(",", "", StringComparison.Ordinal)).GroupBy(x => x).ToDictionary(x => x.Key, x => x.Count());
        if (numsS.Any(x => numsT.GetValueOrDefault(x.Key) < x.Value)) issues.Add("NUMBERS");
        static string Norm(string x) => Regex.Replace(x, @"\s+", "").Replace('–', '-');
        var citesT = Cite.Matches(t).Select(x => Norm(x.Value)).ToHashSet();
        if (Cite.Matches(s).Select(x => Norm(x.Value)).Distinct().Any(x => !citesT.Contains(x))) issues.Add("CITATIONS");
        if (Url.Matches(s).Select(x => x.Value.TrimEnd('.', ',', ';', ')')).Any(x => !t.Contains(x, StringComparison.Ordinal))) issues.Add("URLS");
        if ((lang.StartsWith("zh", StringComparison.Ordinal) || lang.StartsWith("ja", StringComparison.Ordinal) || lang.StartsWith("ko", StringComparison.Ordinal)) && Py.Letters(s) > 40 && !ParagraphImpl.HasCjk(t)) issues.Add("WRONG_LANGUAGE");
        double ratio = (double)Py.Length(t) / Math.Max(1, Py.Length(s));
        if (Py.Length(s) > 60 && (ratio < 0.12 || ratio > 4)) issues.Add("LENGTH");
        return issues;
    }
    internal static List<KeyValuePair<string, string>> ParseGlossary(string text)
    {
        var result = new List<KeyValuePair<string, string>>();
        foreach (var raw in Py.SplitLines(text))
        {
            string line = raw.Split('#')[0].Trim();
            var m = Regex.Match(line, @"(.+?)\s*(?:=|:|\t)\s*(.+)");
            if (!m.Success) continue;
            string k = m.Groups[1].Value.Trim(), v = m.Groups[2].Value.Trim();
            int at = result.FindIndex(x => x.Key == k);
            if (at >= 0) result[at] = new(k, v); else result.Add(new(k, v));
        }
        return result;
    }
    internal static List<KeyValuePair<string, string>> GlossaryFor(string text, IEnumerable<KeyValuePair<string, string>> glossary) =>
        glossary.Where(x => text.Contains(x.Key, StringComparison.OrdinalIgnoreCase)).ToList();
}
