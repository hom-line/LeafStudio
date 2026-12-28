using System.Text.Json.Nodes;
using P = (double X, double Y);

namespace DuplexScanPDF.Dsp.Handwriting;

/// <summary>The authored GlyphSense tables (GlyphTemplates.json, made by tools/s51e2_glyph_data.py from the Python
/// source): GLYPHS in the dict's order, digit / lowercase variants, Hanzi parts and relations, structure variants and
/// confusable pairs.</summary>
internal static class GlyphTemplates
{
    private static readonly Lazy<Data> _data = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);
    public static Data Get => _data.Value;

    public sealed class Data
    {
        public required List<KeyValuePair<string, P[][]>> Glyphs;
        public required Dictionary<string, P[][]> GlyphOf;
        public required List<KeyValuePair<string, P[][][]>> DigitVariants, LowercaseVariants;
        public required List<KeyValuePair<string, P[][]>> Parts, StructureVariants;
        public required Dictionary<string, string[]> ComponentRelations;
        public required Dictionary<string, string[]> Confusable;   // key: the two characters in code point order
        public required Dictionary<string, string> LanguageOf;
    }

    private static P[][] Paths(JsonNode? node) =>
        node!.AsArray().Select(s => s!.AsArray().Select(p => ((double)p![0]!, (double)p[1]!)).ToArray()).ToArray();

    private static Data Load()
    {
        using var stream = typeof(GlyphTemplates).Assembly.GetManifestResourceStream("Leaf.Handwriting.GlyphTemplates.json")
            ?? throw new InvalidOperationException("GlyphTemplates.json is not embedded");
        var root = JsonNode.Parse(stream)!.AsObject();
        var glyphs = root["glyphs"]!.AsArray().Select(e => KeyValuePair.Create((string)e![0]!, Paths(e[1]))).ToList();
        List<KeyValuePair<string, P[][][]>> Variants(string key) => root[key]!.AsArray()
            .Select(e => KeyValuePair.Create((string)e![0]!, e[1]!.AsArray().Select(Paths).ToArray())).ToList();
        var language = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (g, _) in glyphs)
            language[g] = Py.InHanziRange(g) ? "zh-TW" : (g.Length > 0 && "+−=×/÷√△□○".Contains(g, StringComparison.Ordinal) ? "math" : "en");
        return new Data
        {
            Glyphs = glyphs,
            GlyphOf = glyphs.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
            DigitVariants = Variants("digit_variants"),
            LowercaseVariants = Variants("lowercase_variants"),
            Parts = root["parts"]!.AsArray().Select(e => KeyValuePair.Create((string)e![0]!, Paths(e[1]))).ToList(),
            StructureVariants = root["structure_variants"]!.AsArray().Select(e => KeyValuePair.Create((string)e![0]!, Paths(e[1]))).ToList(),
            ComponentRelations = root["component_relations"]!.AsArray().ToDictionary(e => (string)e![0]!,
                e => e![1]!.AsArray().Select(v => (string)v!).ToArray(), StringComparer.Ordinal),
            Confusable = root["confusable"]!.AsArray().ToDictionary(e => (string)e![0]!,
                e => e![1]!.AsArray().Select(v => (string)v!).ToArray(), StringComparer.Ordinal),
            LanguageOf = language,
        };
    }
}

/// <summary>glyphsense_v79.GlyphCandidate.</summary>
internal sealed record GlyphCandidate(string Text, double Score, string Source);
