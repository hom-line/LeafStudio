using System.Collections.Concurrent;
using P = (double X, double Y);

namespace DuplexScanPDF.Dsp.Handwriting;

/// <summary>glyphsense_hanzi_parts_v7910: Hanzi left-right / top-bottom component scores.</summary>
internal static class HanziParts7910
{
    private static readonly (double, double) LrBand = (.26, .66), TbBand = (.20, .62);

    private static List<P[]> Paths(IReadOnlyList<IReadOnlyList<P>> strokes) =>
        Discrimination795.Resample(Glyph.Normalized(strokes), .015).Where(p => p.Length >= 1).ToList();

    private static double Length(P[] path)
    {
        var d = new double[Math.Max(0, path.Length - 1)];
        for (int i = 0; i < d.Length; i++) d[i] = Py.Dist(path[i], path[i + 1]);
        double s = Py.Sum(d);
        return s != 0 ? s : .004;
    }

    public sealed record Split(double Clarity, double Ratio, List<P[]> First, List<P[]> Second);

    public static Split BestSplit(List<P[]> paths, int axis)
    {
        if (paths.Count == 0) return new Split(0.0, .5, [], []);
        double C(P p) => axis == 0 ? p.X : p.Y;
        double lo = double.NaN, hi = double.NaN; bool firstPoint = true;
        foreach (var p in paths)
            foreach (var c in p)
            {
                double v = C(c);
                if (firstPoint) { lo = hi = v; firstPoint = false; continue; }
                if (v < lo) lo = v;
                if (v > hi) hi = v;
            }
        double span = Py.Max(hi - lo, 1e-3);
        var band = axis == 0 ? LrBand : TbBand;
        var lengths = paths.Select(Length).ToArray();
        double total = Py.Sum(lengths);
        var best = new Split(-1.0, .5, [], []);
        const int steps = 21;
        for (int k = 0; k < steps; k++)
        {
            double r = band.Item1 + (band.Item2 - band.Item1) * k / (steps - 1);
            double cut = lo + r * span;
            var first = new List<P[]>(); var second = new List<P[]>(); double straddle = 0;
            for (int n = 0; n < paths.Count; n++)
            {
                var p = paths[n]; double ln = lengths[n];
                var vals = p.Select(C).ToArray();
                double tol = .06 * span;
                double max = vals[0], min = vals[0];
                foreach (double v in vals) { if (v > max) max = v; if (v < min) min = v; }
                if (max <= cut + tol) first.Add(p);
                else if (min >= cut - tol) second.Add(p);
                else
                {
                    straddle += ln;
                    if (Py.Sum(vals) / vals.Length < cut) first.Add(p); else second.Add(p);
                }
            }
            double shareFirst = Py.Sum(first.Select(Length)) / total;
            if (!(.15 <= shareFirst && shareFirst <= .85)) continue;
            double clarity = 1.0 - straddle / total;
            if (clarity > best.Clarity + 1e-9) best = new Split(clarity, r, first, second);
        }
        if (best.Clarity < 0) return new Split(0.0, .5, [], []);
        return best;
    }

    public sealed class Layout
    {
        public required Split Lr, Tb;
        public readonly Dictionary<(int, int), Prepared> PreparedGroups = [];
        public double Clarity(int axis) => axis == 0 ? Lr.Clarity : Tb.Clarity;
        public double Ratio(int axis) => axis == 0 ? Lr.Ratio : Tb.Ratio;
        public List<P[]> Group(int axis, int index)
        {
            var s = axis == 0 ? Lr : Tb;
            return index == 0 ? s.First : s.Second;
        }
    }

    public sealed record Prepared(Glyph.DistanceMap Base, Glyph.DistanceMap Affine, GlyphFeatures Observed);

    public static Layout LayoutVector(IReadOnlyList<IReadOnlyList<P>> strokes)
    {
        var paths = Paths(strokes);
        return new Layout { Lr = BestSplit(paths, 0), Tb = BestSplit(paths, 1) };
    }

    private static readonly Lazy<Dictionary<string, (double Lr, double LrRatio, double Tb, double TbRatio)>> _templateLayouts = new(() =>
    {
        var output = new Dictionary<string, (double, double, double, double)>(StringComparer.Ordinal);
        foreach (var (label, paths) in GlyphTemplates.Get.Glyphs)
            if (Py.InHanziRange(label))
            {
                var v = LayoutVector(paths);
                output[label] = (v.Lr.Clarity, v.Lr.Ratio, v.Tb.Clarity, v.Tb.Ratio);
            }
        return output;
    }, LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<GeometryBank<string>> _partBank = new(() => new GeometryBank<string>(GlyphTemplates.Get.Parts),
        LazyThreadSafetyMode.ExecutionAndPublication);

    private static (string Layout, string[] Parts)? Relation(string label)
    {
        if (!GlyphTemplates.Get.ComponentRelations.TryGetValue(label, out var rec) || rec.Length == 0) return null;
        string layout = rec[^1]; var parts = rec[..^1];
        if (layout is not ("left-right" or "top-bottom") || parts.Length != 2) return null;
        var partNames = GlyphTemplates.Get.Parts.Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal);
        if (parts.Any(p => !partNames.Contains(p))) return null;
        return (layout, parts);
    }

    /// <summary>evidence(label, layout)['part_similarity'] (null when the label has no usable record).</summary>
    private static double? PartSimilarity(string label, Layout observed, out bool known)
    {
        known = _templateLayouts.Value.TryGetValue(label, out var tpl);
        if (!known) return null;
        var rel = Relation(label);
        if (rel is null) return null;
        var (layout, parts) = rel.Value;
        int axis = layout == "left-right" ? 0 : 1;
        var first = observed.Group(axis, 0); var second = observed.Group(axis, 1);
        var bank = _partBank.Value;
        double? a = first.Count > 0 ? FastScore(bank, parts[0], PreparedGroup(observed, axis, 0)) : null;
        double? b = second.Count > 0 ? FastScore(bank, parts[1], PreparedGroup(observed, axis, 1)) : null;
        if (a is null || b is null) return null;
        double tplRatio = axis == 0 ? tpl.LrRatio : tpl.TbRatio;
        double ratio = 1.0 - Py.Min(1.0, Math.Abs(observed.Ratio(axis) - tplRatio) / .30);
        double clarity = observed.Clarity(axis);
        return Py.Round(clarity * (.80 * (a.Value + b.Value) / 2 + .20 * ratio), 4);
    }

    private static readonly ConcurrentDictionary<(string, int), (double Clarity, double Ratio, GeometryBank<int> Bank)?> _halves = new();

    private static (double Clarity, double Ratio, GeometryBank<int> Bank)? TemplateHalves(string label, int axis) =>
        _halves.GetOrAdd((label, axis), key =>
        {
            var s = BestSplit(Paths(GlyphTemplates.Get.GlyphOf[key.Item1]), key.Item2);
            if (s.First.Count == 0 || s.Second.Count == 0) return null;
            var bank = new GeometryBank<int>([KeyValuePair.Create(0, s.First.ToArray()), KeyValuePair.Create(1, s.Second.ToArray())]);
            return (s.Clarity, s.Ratio, bank);
        });

    private static Prepared PreparedGroup(Layout observed, int axis, int index)
    {
        if (!observed.PreparedGroups.TryGetValue((axis, index), out var p))
        {
            var group = observed.Group(axis, index);
            var mask = Glyph.Raster(group);
            p = new Prepared(Glyph.Distance(mask), Glyph.Distance(Glyph.AffineMask(mask)), GeometryBank<int>.PrepareInput(group, mask));
            observed.PreparedGroups[(axis, index)] = p;
        }
        return p;
    }

    private static double FastScore<TKey>(GeometryBank<TKey> bank, TKey label, Prepared prepared) where TKey : notnull
    {
        var t = bank.Features[label];
        double result = .40 * Glyph.ShapeSimilarity(prepared.Base, t.Base!) + .60 * Glyph.ShapeSimilarity(prepared.Affine, t.Affine!);
        result = GeometryBank<TKey>.Combine(result, prepared.Observed, t);
        return Py.Round(Py.Min(1, Py.Max(0, result)), 4);
    }

    private static double? HalvesSimilarity(string label, Layout observed, int axis)
    {
        if (observed.Group(axis, 0).Count == 0 || observed.Group(axis, 1).Count == 0) return null;
        var tpl = TemplateHalves(label, axis);
        if (tpl is null) return 0.0;
        var (tClarity, tRatio, bank) = tpl.Value;
        double[] sims = [FastScore(bank, 0, PreparedGroup(observed, axis, 0)), FastScore(bank, 1, PreparedGroup(observed, axis, 1))];
        double ratio = 1.0 - Py.Min(1.0, Math.Abs(observed.Ratio(axis) - tRatio) / .30);
        return (.80 * Py.Sum(sims) / 2 + .20 * ratio) * (.5 + .5 * tClarity);
    }

    public static double? ComponentScore(string label, Layout observed, double minClarity = .80)
    {
        double num = 0, den = 0;
        foreach (int axis in new[] { 0, 1 })
        {
            double c = observed.Clarity(axis);
            if (c < minClarity) continue;
            double? h = HalvesSimilarity(label, observed, axis);
            if (h is null) continue;
            num += c * h.Value; den += c;
        }
        if (den == 0) return null;
        double value = num / den;
        double? part = PartSimilarity(label, observed, out _);
        if (part is not null) value = .5 * value + .5 * part.Value;
        return value;
    }
}

/// <summary>glyphsense_fusion_v7910: structure / pair / Hanzi demotions and branch recall.</summary>
internal static class Fusion7910
{
    private const int Pool = 14, PairTop = 6;
    private const double KStruct = .30, MaxStruct = .090, KPair = .100, MaxPair = .100, KHanzi = .45, MaxHanzi = .180, MaxTotal = .240;

    private static double Demote(double v, double m) => Py.Max(-m, Py.Min(0.0, v));
    private static bool IsHanzi(string label) => Py.Len(label) == 1 && Py.InHanziRange(label);

    public static List<GlyphCandidate> Fuse(List<GlyphCandidate> candidates, IReadOnlyList<IReadOnlyList<P>> strokes, string mode,
        IReadOnlyDictionary<string, (double A, double B)>? calibration, string crossBranch, IReadOnlyCollection<string> exempt)
    {
        var keep = new HashSet<string>(exempt, StringComparer.Ordinal) { GlyphRanking.Personal };
        var ordered = GlyphRanking.ByScore(candidates);
        if (ordered.Count == 0 || strokes.Count == 0) return ordered;
        var pool = ordered.Take(Pool).Where(c => !keep.Contains(c.Source)).ToList();
        var deltas = new Dictionary<string, double[]>(StringComparer.Ordinal);   // structure, pair, hanzi
        var order = new List<string>();
        foreach (var c in pool) { if (!deltas.ContainsKey(c.Text)) order.Add(c.Text); deltas[c.Text] = new double[3]; }
        var observed = Structure7910.Extract(strokes);
        var agree = new Dictionary<string, double?>(StringComparer.Ordinal);
        foreach (var c in pool) agree[c.Text] = Structure7910.StructuralAgreement(observed, c.Text);
        var known = agree.Values.Where(v => v is not null).Select(v => v!.Value).ToList();
        double bestS = 0;
        if (known.Count > 0) { bestS = known[0]; foreach (double v in known) bestS = Py.Max(bestS, v); }
        foreach (var (text, v) in agree)
            if (v is not null) deltas[text][0] = Demote(KStruct * (v.Value - bestS), MaxStruct);
        if (mode is "auto" or "zh-TW" or "bilingual")
        {
            var hz = pool.Select(c => c.Text).Where(IsHanzi).Take(10).ToList();
            if (hz.Count >= 2)
            {
                var layout = HanziParts7910.LayoutVector(strokes);
                var scores = new List<(string Text, double Value)>();
                foreach (string text in hz)
                    if (HanziParts7910.ComponentScore(text, layout) is double value) scores.Add((text, value));
                if (scores.Count >= 2)
                {
                    double bestH = scores[0].Value;
                    foreach (var (_, value) in scores) bestH = Py.Max(bestH, value);
                    foreach (var (text, value) in scores) deltas[text][2] = Demote(KHanzi * (value - bestH), MaxHanzi);
                }
            }
        }
        var interim = pool.OrderBy(c => -(c.Score + deltas[c.Text][0] + deltas[c.Text][2])).ToList();
        var top = interim.Take(PairTop).Select(c => c.Text).ToList();
        for (int i = 0; i < top.Count; i++)
            for (int j = i + 1; j < top.Count; j++)
            {
                string a = top[i], b = top[j];
                if (Structure7910.PairMargin(observed, a, b) is not double m) continue;
                string loser = m > 0 ? b : a;
                deltas[loser][1] -= KPair * Math.Abs(m);
            }
        foreach (var d in deltas.Values) d[1] = Demote(d[1], MaxPair);
        var totals = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (string t in order) { var d = deltas[t]; totals[t] = Demote(d[0] + d[1] + d[2], MaxTotal); }
        double floor = 0;
        if (totals.Count > 0) { bool f = true; foreach (string t in order) { if (f || totals[t] < floor) floor = totals[t]; f = false; } }
        var adjusted = new List<GlyphCandidate>(ordered.Count);
        foreach (var c in ordered)
        {
            if (keep.Contains(c.Source)) { adjusted.Add(c); continue; }
            if (!totals.TryGetValue(c.Text, out double total)) { adjusted.Add(c with { Score = Py.Max(0.0, c.Score + floor) }); continue; }
            adjusted.Add(c with { Score = Py.Max(0.0, Py.Min(.999, c.Score + total)) });
        }
        if (calibration is { Count: > 0 })
            adjusted = adjusted.Select(c =>
            {
                var (a, b) = calibration.TryGetValue(GlyphRanking.Category(c.Text), out var ab) ? ab : (1.0, 0.0);
                return c with { Score = Py.Max(0.0, Py.Min(.999, a * c.Score + b)) };
            }).ToList();
        var result = GlyphRanking.ByScore(adjusted);
        if (crossBranch == "strict") result = RestoreBranchOrder(ordered, result);
        return result;
    }

    private static List<GlyphCandidate> RestoreBranchOrder(List<GlyphCandidate> original, List<GlyphCandidate> adjusted)
    {
        var queues = new Dictionary<string, Queue<GlyphCandidate>>(StringComparer.Ordinal);
        foreach (var c in adjusted)
        {
            string g = GlyphRanking.Category(c.Text);
            if (!queues.TryGetValue(g, out var q)) queues[g] = q = new Queue<GlyphCandidate>();
            q.Enqueue(c);
        }
        return original.Select(c => queues[GlyphRanking.Category(c.Text)].Dequeue()).ToList();
    }

    public static List<GlyphCandidate> WithBranchRecall(List<GlyphCandidate> ranked, int limit, double margin = .06)
    {
        if (limit < 3 || ranked.Count <= limit) return ranked.Take(limit).ToList();
        var head = ranked.Take(limit).ToList();
        double lead = ranked[0].Score;
        var present = head.Select(c => GlyphRanking.Category(c.Text)).ToHashSet(StringComparer.Ordinal);
        foreach (var c in ranked.Skip(limit))
        {
            string g = GlyphRanking.Category(c.Text);
            if (present.Contains(g) || lead - c.Score > margin) continue;
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var x in head) counts[GlyphRanking.Category(x.Text)] = counts.GetValueOrDefault(GlyphRanking.Category(x.Text)) + 1;
            for (int i = head.Count - 1; i > 0; i--)
                if (counts[GlyphRanking.Category(head[i].Text)] > 1)
                {
                    head.RemoveAt(i); head.Add(c); present.Add(g); break;
                }
        }
        return head;
    }
}
