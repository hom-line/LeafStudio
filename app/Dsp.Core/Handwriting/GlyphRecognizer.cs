using System.Text.Json;
using P = (double X, double Y);

namespace DuplexScanPDF.Dsp.Handwriting;

/// <summary>glyphsense_v79.GlyphRecognizer (recognize and _finish) with the engines gs01 / v7910 / v799 / v798.</summary>
internal sealed class GlyphRecognizer
{
    private const double MemoryWeight = 1.015;
    private const string StructureSource = "GlyphSense 結構比對（實驗）";
    private const string DigitSource = "GlyphSense 手繪數字變體（實驗）";
    private const string LowerSource = "GlyphSense 小寫筆畫變體（實驗）";

    private sealed class Banks
    {
        public required GeometryBank<string> Base, Digits, Lower;
    }

    private static readonly Lazy<Banks> _banks = new(() =>
    {
        var t = GlyphTemplates.Get;
        return new Banks
        {
            Base = new GeometryBank<string>(t.Glyphs),
            Digits = new GeometryBank<string>(t.DigitVariants.SelectMany(kv => kv.Value.Select((p, i) => KeyValuePair.Create(kv.Key + "@" + i, p)))),
            Lower = new GeometryBank<string>(t.LowercaseVariants.SelectMany(kv => kv.Value.Select((p, i) => KeyValuePair.Create(kv.Key + "@" + i, p)))),
        };
    }, LazyThreadSafetyMode.ExecutionAndPublication);

    public static void Warm() => _ = _banks.Value;

    public string Engine { get; }
    public IReadOnlyDictionary<string, (double A, double B)>? Calibration { get; }
    private readonly HandwritingMemoryStore? _memory;
    private readonly AuthorBank? _authorBank;
    private List<(string Label, P[][] Strokes)>? _examples;

    public GlyphRecognizer(HandwritingMemoryStore? memory, string engine, IReadOnlyDictionary<string, (double A, double B)>? calibration,
        AuthorBank? authorBank)
    {
        if (engine is not ("gs01" or "v7910" or "v799" or "v798")) throw new ArgumentException("Unknown GlyphSense engine");
        _memory = memory; Engine = engine; Calibration = calibration; _authorBank = authorBank;
    }

    private static readonly Dictionary<string, string[]?> Allowed = new(StringComparer.Ordinal)
    {
        ["auto"] = null, ["zh-TW"] = ["zh-TW"], ["en"] = ["en"], ["math"] = ["math", "en"], ["shapes"] = ["math"],
        ["bilingual"] = ["zh-TW", "en"], ["digits"] = ["digits"], ["letters"] = ["letters"],
        ["uppercase"] = ["uppercase"], ["lowercase"] = ["lowercase"],
    };

    private static bool ClassOnly(string mode) => mode is "digits" or "letters" or "uppercase" or "lowercase";

    /// <summary>The per-mode label filters of recognize (memory and the base bank use the same ones).</summary>
    private static bool ModeKeeps(string mode, string label)
    {
        bool ascii = Py.IsAscii(label);
        return mode switch
        {
            "digits" => ascii && Py.IsAsciiDigit(label),
            "letters" => ascii && Py.IsAsciiAlpha(label),
            "uppercase" => ascii && Py.IsAsciiAlpha(label) && Py.IsUpperAscii(label),
            "lowercase" => ascii && Py.IsAsciiAlpha(label) && Py.IsLowerAscii(label),
            _ => true,
        };
    }

    public List<GlyphCandidate> Recognize(IReadOnlyList<IReadOnlyList<P>> strokes, string mode, int limit, bool useMemory,
        (int W, int H)? canvas, (double Top, double Bottom)? placement)
    {
        if (!(1 <= limit && limit <= 20)) throw new ArgumentException("limit out of range");
        if (strokes.Count > 256) throw new ArgumentException("筆畫過多");
        if (strokes.Count == 0) return [];
        var normalized = Glyph.RestoreBoardAspect(strokes, canvas);
        var inputMask = Glyph.Raster(normalized);
        if (!Allowed.TryGetValue(mode, out var permitted)) throw new ArgumentException("Unknown recognition mode");
        var banks = _banks.Value;
        var scores = new List<GlyphCandidate>();
        var observed = GeometryBank<string>.PrepareInput(normalized, inputMask);
        var inputBase = Glyph.Distance(inputMask);
        var inputAffine = Glyph.Distance(Glyph.AffineMask(inputMask));
        var language = GlyphTemplates.Get.LanguageOf;
        foreach (string label in banks.Base.Keys)
        {
            if (mode == "digits" && !Py.IsAscii(label)) continue;
            if (!ModeKeeps(mode, label)) continue;
            if (permitted is not null && !ClassOnly(mode) && !permitted.Contains(language[label])) continue;
            double sim = banks.Base.Score(inputBase, inputAffine, true, label, observed);
            scores.Add(new GlyphCandidate(label, sim, StructureSource));
        }
        if (mode is not ("zh-TW" or "shapes" or "letters" or "uppercase" or "lowercase"))
            foreach (string key in banks.Digits.Keys)
            {
                double sim = banks.Digits.Score(inputBase, inputAffine, true, key, observed);
                scores.Add(new GlyphCandidate(key[..1], Py.Max(0.0, sim - .016), DigitSource));
            }
        if (mode is not ("zh-TW" or "shapes" or "digits" or "uppercase"))
            foreach (string key in banks.Lower.Keys)
            {
                double sim = banks.Lower.Score(inputBase, inputAffine, true, key, observed);
                scores.Add(new GlyphCandidate(key[..1], Py.Max(0.0, sim - .016), LowerSource));
            }
        bool authorEnabled = false;
        AuthorBank? bank = null;
        if (Engine == "gs01")
        {
            try
            {
                bank = _authorBank ?? AuthorBank.Shared();
                if (bank is not null)
                {
                    var found = bank.Candidates(normalized, inputBase, inputAffine, observed, mode);
                    foreach (var (ch, sim) in found)
                    {
                        if (permitted is not null && !ClassOnly(mode))
                        {
                            string? lang = language.TryGetValue(ch, out var l) ? l : bank.LanguageOf.GetValueOrDefault(ch);
                            if (lang is null || !permitted.Contains(lang)) continue;
                        }
                        scores.Add(new GlyphCandidate(ch, Py.Round(Py.Max(0.0, Py.Min(.999, sim)), 4), AuthorBank.SourceLabel));
                    }
                    authorEnabled = true;
                }
            }
            catch (Exception e) when (e is IOException or ArgumentException or KeyNotFoundException or IndexOutOfRangeException or InvalidDataException) { }
        }
        if (useMemory && _memory is not null)
        {
            _examples ??= _memory.Examples(300).Select(e => (e.Label, e.Strokes)).ToList();
            var prelim = new List<(double Rough, string Label, P[][] Previous, Mask Mask)>();
            foreach (var (label, paths) in _examples)
            {
                string lang = Py.Chars(label).Any(Py.InHanziRange) ? "zh-TW" : "+−=×/÷√△□○".Contains(label, StringComparison.Ordinal) ? "math" : "en";
                if (mode == "digits" && !(Py.IsAscii(label) && Py.IsAsciiDigit(label))) continue;
                if (!ModeKeeps(mode, label)) continue;
                if (permitted is not null && !ClassOnly(mode) && !permitted.Contains(lang)) continue;
                if (Py.Len(label) != 1) continue;
                try
                {
                    var previous = Glyph.RestoreBoardAspect(paths, canvas);
                    var mask = Glyph.Raster(previous);
                    prelim.Add((Glyph.Similarity(inputMask, mask), label, previous, mask));
                }
                catch (ArgumentException) { }
            }
            var inputSig = Glyph.StrokeSignature(normalized);
            foreach (var (_, label, previous, mask) in prelim.OrderBy(p => -p.Rough).Take(16))
            {
                double sim = .40 * Glyph.ShapeSimilarity(inputBase, Glyph.Distance(mask))
                    + .60 * Glyph.ShapeSimilarity(inputAffine, Glyph.Distance(Glyph.AffineMask(mask)));
                sim = .86 * sim + .14 * Glyph.DirectionSimilarity(inputSig, Glyph.StrokeSignature(previous));
                scores.Add(new GlyphCandidate(label, Py.Min(.999, sim * MemoryWeight), GlyphRanking.Personal));
            }
        }
        var ranked = Finish(scores, inputMask, normalized, mode, limit);
        if (authorEnabled)
        {
            var builtin = scores.Where(c => c.Source != AuthorBank.SourceLabel).ToList();
            if (builtin.Count > 0 && AuthorBank.TwinsIn(ranked))
            {
                try
                {
                    var b = Finish(builtin, inputMask, normalized, mode, builtin.Count);
                    var order = new Dictionary<string, double>(StringComparer.Ordinal);
                    foreach (var c in b) order[c.Text] = c.Score;
                    ranked = AuthorBank.OrderTwins(ranked, order);
                }
                catch (Exception e) when (e is ArgumentException or KeyNotFoundException or IndexOutOfRangeException) { }
            }
            if (placement is not null && bank is not null)
                ranked = bank.OrderTwinsByPlacement(ranked, placement.Value);
        }
        return ranked;
    }

    private List<GlyphCandidate> Finish(List<GlyphCandidate> scores, Mask inputMask, P[][] normalized, string mode, int limit)
    {
        var best = new Dictionary<string, GlyphCandidate>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var c in scores)
        {
            if (!best.TryGetValue(c.Text, out var b)) { best[c.Text] = c; order.Add(c.Text); }
            else if (c.Score > b.Score) best[c.Text] = c;
        }
        var balanced = GlyphRanking.RerankChinese(order.Select(t => best[t]).ToList(), inputMask, mode);
        if (Engine != "v798")
        {
            try { balanced = GlyphRanking.Fuse799(balanced, inputMask, mode); }
            catch (ArgumentException) { }
        }
        var ranked = GlyphRanking.ByScore(balanced);
        if (Engine is "v7910" or "gs01")
        {
            try
            {
                var fused = Fusion7910.Fuse(ranked, normalized, mode, Calibration, "evidence", []);
                return Fusion7910.WithBranchRecall(fused, limit);
            }
            catch (Exception e) when (e is ArgumentException or KeyNotFoundException or IndexOutOfRangeException or DivideByZeroException) { }
        }
        return ranked.Take(limit).ToList();
    }

    /// <summary>glyphsense_fusion_v7910.load_calibration: a validated calibration file or null.</summary>
    public static IReadOnlyDictionary<string, (double A, double B)>? LoadCalibration(string? userData)
    {
        string root = userData ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string path = Path.Combine(DataFolders.Roaming(root), "glyphsense_calibration_v7910.json");
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > 200_000) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var data = doc.RootElement;
            if (data.ValueKind != JsonValueKind.Object) return null;
            if (!data.TryGetProperty("schema", out var s) || s.ValueKind != JsonValueKind.String || s.GetString() != "duplexscanpdf.glyphsense.calibration.v7910") return null;
            if (!data.TryGetProperty("validated_on_holdout", out var v) || v.ValueKind != JsonValueKind.True) return null;
            if (!data.TryGetProperty("groups", out var groups) || groups.ValueKind != JsonValueKind.Object) return null;
            var clean = new Dictionary<string, (double, double)>(StringComparer.Ordinal);
            foreach (var g in groups.EnumerateObject())
            {
                var e = g.Value;
                if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("count", out var cn) || !e.TryGetProperty("scale", out var sc) ||
                    !e.TryGetProperty("offset", out var of) || cn.ValueKind != JsonValueKind.Number || sc.ValueKind != JsonValueKind.Number ||
                    of.ValueKind != JsonValueKind.Number) return null;
                double n = Math.Truncate(cn.GetDouble()), a = sc.GetDouble(), b = of.GetDouble();
                if (n < 30 || !(.5 <= a && a <= 1.5) || !(-.1 <= b && b <= .1)) return null;
                clean[g.Name] = (a, b);
            }
            return clean.Count > 0 ? clean : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
}
