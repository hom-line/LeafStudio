using DuplexScanPDF.Imaging.Enhance;

namespace DuplexScanPDF.Dsp.Handwriting;

/// <summary>glyphsense_chinese_v798 (spatial signature rerank), glyphsense_topology_v799, glyphsense_router_v799 and
/// glyphsense_fusion_v799 (the parts that decide scores; diagnostics are not kept).</summary>
internal static class GlyphRanking
{
    public const string Personal = "個人已確認筆跡";

    /// <summary>sorted(..., key=lambda c: (-c.score, c.text)).</summary>
    public static List<GlyphCandidate> ByScore(IEnumerable<GlyphCandidate> items) =>
        items.OrderBy(c => -c.Score).ThenBy(c => c.Text, Py.Order).ToList();

    // ------------------------------------------------------------------ V7.9.8
    public static double[] SpatialSignature(Mask m, int cells = 4)
    {
        int w = m.Width, h = m.Height;
        var hist = new double[cells * cells];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (m[x, y] >= 128)
                    hist[Math.Min(cells - 1, y * cells / h) * cells + Math.Min(cells - 1, x * cells / w)] += 1.0;
        double total = Py.Sum(hist);
        if (total <= 0) return hist;
        return hist.Select(v => v / total).ToArray();
    }

    private static readonly Lazy<Dictionary<string, double[]>> _spatialRefs = new(() =>
        GlyphTemplates.Get.Glyphs.ToDictionary(kv => kv.Key, kv => SpatialSignature(Glyph.Raster(kv.Value)), StringComparer.Ordinal));

    public static List<GlyphCandidate> RerankChinese(List<GlyphCandidate> candidates, Mask inputMask, string mode)
    {
        if (mode is not ("auto" or "zh-TW" or "bilingual")) return candidates;
        var obs = SpatialSignature(inputMask);
        var refs = _spatialRefs.Value;
        var updated = new List<GlyphCandidate>(candidates.Count);
        foreach (var cand in candidates)
        {
            if (!refs.TryGetValue(cand.Text, out var r) || cand.Source == Personal) { updated.Add(cand); continue; }
            double agreement = Py.Max(0.0, 1.0 - .5 * Glyph.AbsSum(obs, r));
            double adjustment = Py.Max(-.028, Py.Min(.028, .09 * (agreement - .70)));
            updated.Add(cand with { Score = Py.Max(0.0, Py.Min(1.0, cand.Score + adjustment)) });
        }
        return updated;
    }

    // ------------------------------------------------------------------ V7.9.9
    public static double[] TopologySignature(Mask mask)
    {
        byte[] image = PillowGlyph.Resize(mask.Data, mask.Width, mask.Height, 24, 24, PillowGlyph.Filter.Bilinear);
        bool Ink(int x, int y) => image[y * 24 + x] >= 65;
        var rows = new double[24]; var cols = new double[24];
        for (int j = 0; j < 24; j++) { int n = 0; for (int i = 0; i < 24; i++) if (image[j * 24 + i] >= 65) n++; rows[j] = n / 24.0; }
        for (int i = 0; i < 24; i++) { int n = 0; for (int j = 0; j < 24; j++) if (image[j * 24 + i] >= 65) n++; cols[i] = n / 24.0; }
        var quadrants = new double[16];
        for (int by = 0; by < 4; by++)
            for (int bx = 0; bx < 4; bx++)
            {
                int n = 0;
                for (int y = by * 6; y < (by + 1) * 6; y++)
                    for (int x = bx * 6; x < (bx + 1) * 6; x++)
                        if (Ink(x, y)) n++;
                quadrants[by * 4 + bx] = n / 36.0;
            }
        static int Runs(IEnumerable<bool> bits)
        {
            int n = 0; bool previous = false;
            foreach (bool bit in bits) { if (bit && !previous) n++; previous = bit; }
            return n;
        }
        int[] at = [5, 9, 13, 17, 21];
        var rowRuns = at.Select(y => Math.Min(3, Runs(Enumerable.Range(0, 24).Select(x => Ink(x, y)))) / 3.0);
        var colRuns = at.Select(x => Math.Min(3, Runs(Enumerable.Range(0, 24).Select(y => Ink(x, y)))) / 3.0);
        return [.. rows, .. cols, .. quadrants, .. rowRuns, .. colRuns];
    }

    public static double Agreement(double[] left, double[] right)
    {
        if (left.Length != right.Length) throw new ArgumentException("signature shape mismatch");
        return Py.Max(0.0, 1.0 - Glyph.AbsSum(left, right) / left.Length);
    }

    private static readonly Lazy<Dictionary<string, double[]>> _topologyRefs = new(() =>
        GlyphTemplates.Get.Glyphs.ToDictionary(kv => kv.Key, kv => TopologySignature(Glyph.Raster(kv.Value)), StringComparer.Ordinal));

    public static List<GlyphCandidate> Fuse799(List<GlyphCandidate> candidates, Mask inputMask, string mode)
    {
        if (mode is not ("auto" or "bilingual")) return ByScore(candidates);
        var observed = TopologySignature(inputMask);
        var refs = _topologyRefs.Value;
        var adjusted = new List<GlyphCandidate>(candidates.Count);
        foreach (var cand in candidates)
        {
            double change = 0.0;
            if (cand.Source != Personal && refs.TryGetValue(cand.Text, out var r))
            {
                double compatible = Agreement(observed, r);
                change = Py.Max(-.026, Py.Min(.026, .14 * (compatible - .86)));
            }
            adjusted.Add(cand with { Score = Py.Max(0.0, Py.Min(.999, cand.Score + change)) });
        }
        return ByScore(adjusted);
    }

    /// <summary>glyphsense_router_v799.category.</summary>
    public static string Category(string label)
    {
        if (Py.Len(label) != 1) return "other";
        if (Py.InHanziRange(label)) return "zh-TW";
        if (Py.IsAscii(label) && Py.IsAsciiDigit(label)) return "digits";
        if (Py.IsAscii(label) && Py.IsAsciiAlpha(label)) return Py.IsUpperAscii(label) ? "uppercase" : "lowercase";
        return "math";
    }
}
