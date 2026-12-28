using System.Collections.Concurrent;
using System.Text.Json;
using DuplexScanPDF.Imaging.Enhance;
using P = (double X, double Y);

namespace DuplexScanPDF.Dsp.Handwriting;

/// <summary>One author-bank template (glyphsense_authorbank_gs01 items). The prefilter vector and the geometry
/// descriptors depend only on the strokes, so they are kept on the item and shared by every bank holding it
/// (Python shares the vectors through _VECTOR_CACHE and rebuilds the descriptors per bank: same values).</summary>
internal sealed class BankItem
{
    public required string Char, Category, Variant;
    public string? Guide, Provenance;
    public required double[] Box;
    public required P[][] Strokes;
    private float[]? _vector;
    private GeometryBank<int>? _features;
    private readonly object _lock = new();

    public float[] Vector { get { lock (_lock) return _vector ??= AuthorBank.VectorOf(Strokes); } }
    public GeometryBank<int> Features { get { lock (_lock) return _features ??= new GeometryBank<int>([KeyValuePair.Create(0, Strokes)]); } }
}

/// <summary>glyphsense_authorbank_gs01.AuthorBank and shared_bank, plus the shape-twin policies.</summary>
internal sealed class AuthorBank
{
    public const string SourceLabel = "GS-0.1 作者手寫模板";
    public const string TwinSourceLabel = "GS-0.1 形近字（順序依 V7.9.10）";
    public const string PlacementSourceLabel = "GS-0.2 形近字（依格線位置）";
    public const string Synthetic = "synthetic-from-author", Imitated = "imitated-from-author", Confirmed = "confirmed-by-author";
    private const int ShortlistK = 30, SingleShortlistK = 240, SyntheticPerTemplate = 2;
    private const double ConfirmedDiscount = .01;
    private static readonly string[] OutputCategories = ["upper", "lower", "digit", "math", "punct", "hanzi"];
    private static readonly Dictionary<string, string[]> ModeCategories = new(StringComparer.Ordinal)
    {
        ["auto"] = OutputCategories, ["bilingual"] = ["upper", "lower", "digit", "hanzi", "punct"],
        ["zh-TW"] = ["hanzi"], ["en"] = ["upper", "lower", "digit", "punct"], ["math"] = ["math", "digit", "upper", "lower"],
        ["shapes"] = ["math"], ["digits"] = ["digit"], ["letters"] = ["upper", "lower"],
        ["uppercase"] = ["upper"], ["lowercase"] = ["lower"],
    };
    private static readonly string[] ShapeTwins = ["−-_一", "=二", "oO0○〇", "xX×", ",，", ".。", "!！", "?？", ":：",
        ";；", "(（", ")）", "cC", "pP", "sS", "uU", "vV", "wW", "zZ", "kK", "l1|I", "口□", "+十", "/／"];
    private static readonly Dictionary<string, int> TwinOf = BuildTwins();

    private static Dictionary<string, int> BuildTwins()
    {
        var d = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int g = 0; g < ShapeTwins.Length; g++) foreach (string ch in Py.Chars(ShapeTwins[g])) d[ch] = g;
        return d;
    }

    public readonly List<BankItem> Items;
    public readonly Dictionary<string, string> CategoryOf = new(StringComparer.Ordinal);
    public readonly Dictionary<string, string> LanguageOf = new(StringComparer.Ordinal);
    public readonly Dictionary<string, List<(double Top, double Bottom)>> Vertical = new(StringComparer.Ordinal);
    public int Count => Items.Count;
    public int MaxPerChar;
    public int? ShortlistOverride;
    private readonly int[] _always;

    private AuthorBank(List<BankItem> items, int maxPerChar)
    {
        Items = items;
        MaxPerChar = maxPerChar;
        foreach (var it in items)
            if (OutputCategories.Contains(it.Category)) CategoryOf.TryAdd(it.Char, it.Category);
        foreach (var (ch, cat) in CategoryOf) LanguageOf[ch] = LanguageFor(ch, cat);
        foreach (var it in items)
        {
            if (it.Provenance is Synthetic or Imitated) continue;
            if (it.Guide == "latin" && OutputCategories.Contains(it.Category))
            {
                if (!Vertical.TryGetValue(it.Char, out var list)) Vertical[it.Char] = list = [];
                list.Add((it.Box[1], it.Box[3]));
            }
        }
        _always = Enumerable.Range(0, items.Count).Where(i => items[i].Provenance == Confirmed).ToArray();
    }

    public static string LanguageFor(string ch, string category) => category switch
    {
        "hanzi" => "zh-TW",
        "math" => "math",
        "punct" when char.ConvertToUtf32(ch, 0) >= 0x3000 => "zh-TW",
        _ => "en",
    };

    // ------------------------------------------------------------------ the prefilter vector
    public static float[] VectorOf(P[][] strokes)
    {
        var m = Glyph.Raster(strokes);
        var a = Glyph.AffineMask(m);
        byte[] r1 = PillowGlyph.Resize(m.Data, 40, 40, 20, 20, PillowGlyph.Filter.Bicubic);
        byte[] r2 = PillowGlyph.Resize(a.Data, 40, 40, 20, 20, PillowGlyph.Filter.Bicubic);
        long sq = 0;
        foreach (byte v in r1) sq += v * v;
        foreach (byte v in r2) sq += v * v;
        double n = Math.Sqrt(sq);
        if (n == 0) n = 1.0;
        var output = new float[800];
        for (int i = 0; i < 400; i++) output[i] = (float)(r1[i] / n);
        for (int i = 0; i < 400; i++) output[400 + i] = (float)(r2[i] / n);
        return output;
    }

    public List<int> Shortlist(P[][] strokes, string[] allowed, int? k = null)
    {
        int limit = k ?? ShortlistOverride ?? ShortlistK;
        float[] v = VectorOf(strokes);
        var sims = new float[Items.Count];
        for (int row = 0; row < Items.Count; row++)
        {
            float[] m = Items[row].Vector;
            double sum = 0;
            for (int c = 0; c < 800; c++) sum += (double)m[c] * v[c];
            sims[row] = (float)sum;
        }
        // E9 A: positions may differ from numpy's argsort only among equal similarities; ties go by index.
        var order = Enumerable.Range(0, Items.Count).OrderByDescending(i => sims[i]).ThenBy(i => i);
        var output = new List<int>(); var per = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (int i in order)
        {
            var it = Items[i];
            if (!allowed.Contains(it.Category)) continue;
            if (MaxPerChar > 0 && it.Provenance == Synthetic)
            {
                int count = per.GetValueOrDefault(it.Char);
                if (count >= MaxPerChar) continue;
                per[it.Char] = count + 1;
            }
            output.Add(i);
            if (output.Count >= limit) break;
        }
        return output;
    }

    /// <summary>candidates(strokes, mask, observed, mode): the best score per character, in first-seen order.</summary>
    public List<KeyValuePair<string, double>> Candidates(P[][] strokes, Glyph.DistanceMap inputBase, Glyph.DistanceMap inputAffine,
        GlyphFeatures observed, string mode)
    {
        var allowed = (ModeCategories.TryGetValue(mode, out var m) ? m : OutputCategories).Where(OutputCategories.Contains).ToArray();
        var todo = Shortlist(strokes, allowed);
        if (_always.Length > 0)
        {
            var seen = todo.ToHashSet();
            todo.AddRange(_always.Where(i => !seen.Contains(i) && allowed.Contains(Items[i].Category)));
        }
        var best = new Dictionary<string, double>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (int i in todo)
        {
            var it = Items[i];
            double score = it.Features.Score(inputBase, inputAffine, strokes.Length > 0, 0, observed);
            if (it.Provenance == Synthetic) score -= 0.0;
            else if (it.Provenance == Imitated) score -= 0.0;
            else if (it.Provenance == Confirmed) score -= ConfirmedDiscount;
            if (score > (best.TryGetValue(it.Char, out double b) ? b : -1.0))
            {
                if (!best.ContainsKey(it.Char)) order.Add(it.Char);
                best[it.Char] = score;
            }
        }
        return order.Select(ch => KeyValuePair.Create(ch, best[ch])).ToList();
    }

    // ------------------------------------------------------------------ shape twins
    public static bool TwinsIn(IEnumerable<GlyphCandidate> candidates)
    {
        var seen = new HashSet<int>();
        foreach (var c in candidates)
            if (TwinOf.TryGetValue(c.Text, out int g) && !seen.Add(g)) return true;
        return false;
    }

    public static List<GlyphCandidate> OrderTwins(List<GlyphCandidate> candidates, Dictionary<string, double> builtin)
    {
        var items = candidates.ToList();
        var groups = new Dictionary<int, List<int>>(); var groupOrder = new List<int>();
        for (int i = 0; i < items.Count; i++)
            if (TwinOf.TryGetValue(items[i].Text, out int g))
            {
                if (!groups.TryGetValue(g, out var list)) { groups[g] = list = []; groupOrder.Add(g); }
                list.Add(i);
            }
        foreach (int g in groupOrder)
        {
            var idx = groups[g];
            if (idx.Count < 2 || !idx.Any(i => builtin.ContainsKey(items[i].Text))) continue;
            var slots = idx.OrderBy(i => i).ToList();
            var ord = idx.OrderBy(i => -builtin.GetValueOrDefault(items[i].Text, -1.0)).ThenBy(i => -items[i].Score).ToList();
            var old = items.ToList();
            double? prevKey = null; double prevScore = 0; bool havePrev = false;
            for (int n = 0; n < Math.Min(slots.Count, ord.Count); n++)
            {
                int slot = slots[n], i = ord[n];
                double? key = builtin.TryGetValue(old[i].Text, out double kv) ? kv : null;
                double score = havePrev && key is not null && key == prevKey ? prevScore : old[slot].Score;
                items[slot] = score != old[i].Score ? old[i] with { Score = score, Source = TwinSourceLabel } : old[i];
                prevKey = key; prevScore = score; havePrev = true;
            }
        }
        return items;
    }

    private double? PlacementDistance((double Top, double Bottom) placement, string ch)
    {
        if (!Vertical.TryGetValue(ch, out var boxes) || boxes.Count == 0) return null;
        double best = double.NaN; bool first = true;
        foreach (var (y0, y1) in boxes)
        {
            double d = Math.Abs(placement.Top - y0) + Math.Abs(placement.Bottom - y1);
            if (first || d < best) best = d;
            first = false;
        }
        return best;
    }

    public List<GlyphCandidate> OrderTwinsByPlacement(List<GlyphCandidate> candidates, (double Top, double Bottom) placement, double margin = .04)
    {
        var items = candidates.ToList();
        var groups = new Dictionary<int, List<(int I, double D)>>(); var groupOrder = new List<int>();
        for (int i = 0; i < items.Count; i++)
            if (TwinOf.TryGetValue(items[i].Text, out int g) && PlacementDistance(placement, items[i].Text) is double d)
            {
                if (!groups.TryGetValue(g, out var list)) { groups[g] = list = []; groupOrder.Add(g); }
                list.Add((i, d));
            }
        foreach (int g in groupOrder)
        {
            var members = groups[g];
            if (members.Count < 2) continue;
            var ds = members.Select(m => m.D).OrderBy(x => x).ToList();
            if (ds[1] - ds[0] < margin) continue;
            var slots = members.Select(m => m.I).OrderBy(i => i).ToList();
            var ord = members.OrderBy(m => m.D).ThenBy(m => m.I).Select(m => m.I).ToList();
            var old = items.ToList();
            for (int n = 0; n < slots.Count; n++)
                if (slots[n] != ord[n]) items[slots[n]] = old[ord[n]] with { Score = old[slots[n]].Score, Source = PlacementSourceLabel };
        }
        return items;
    }

    // ------------------------------------------------------------------ files and the shared banks
    public static string? DataFolder()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            string s = Path.Combine(d.FullName, "glyphsense_data");
            if (File.Exists(Path.Combine(s, "author_templates_gs01.json"))) return s;
        }
        return null;
    }

    public static string? BankPath() => DataFolder() is { } d ? Path.Combine(d, "author_templates_gs01.json") : null;

    private static readonly object _sharedLock = new();
    // S5.2d (D1, Q19 A): written only under _sharedLock (one build at a time); AvailableNoWait reads it without the lock.
    private static readonly ConcurrentDictionary<string, AuthorBank?> _shared = new(StringComparer.Ordinal);
    private static readonly List<string> _sharedLists = [];
    private static (string Key, List<BankItem> Items)? _base;
    private static (string Key, List<BankItem> Items)? _synth;
    private static (string Key, List<BankItem> Items)? _imitated;

    public static bool Available() => BankPath() is { } p && File.Exists(p);

    private static List<BankItem> ParseItems(JsonElement array, Func<JsonElement, bool>? keep = null)
    {
        var output = new List<BankItem>();
        foreach (var it in array.EnumerateArray())
        {
            if (keep is not null && !keep(it)) continue;
            output.Add(new BankItem
            {
                Char = it.GetProperty("char").GetString()!, Category = it.GetProperty("category").GetString()!,
                Variant = it.TryGetProperty("variant", out var v) ? v.GetString() ?? "" : "",
                Guide = it.TryGetProperty("guide", out var g) && g.ValueKind == JsonValueKind.String ? g.GetString() : null,
                Provenance = it.TryGetProperty("provenance", out var pv) && pv.ValueKind == JsonValueKind.String ? pv.GetString() : null,
                Box = it.TryGetProperty("box", out var b) && b.ValueKind == JsonValueKind.Array ? b.EnumerateArray().Select(x => x.GetDouble()).ToArray() : [],
                Strokes = it.GetProperty("strokes").EnumerateArray()
                    .Select(s => s.EnumerateArray().Select(p => (p[0].GetDouble(), p[1].GetDouble())).ToArray()).ToArray(),
            });
        }
        return output;
    }

    private static List<BankItem> BaseItems(string path)
    {
        var info = new FileInfo(path);
        string key = path + "|" + info.LastWriteTimeUtc.Ticks + "|" + info.Length;
        if (_base is { } hit && hit.Key == key) return hit.Items;
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schema", out var s) || s.GetString() != "duplexscanpdf.glyphsense.author-bank.gs01")
            throw new InvalidDataException("not a GlyphSense GS-0.1 author bank");
        if (!root.TryGetProperty("license", out var l) || l.GetString() != "author-owned") throw new InvalidDataException("author bank must be author-owned");
        var items = ParseItems(root.GetProperty("items"));
        if (items.Count == 0) throw new InvalidDataException("empty author bank");
        _base = (key, items);
        _synth = null;
        return items;
    }

    /// <summary>load_imitated(): GS-0.4 imitated glyph items (empty when the file is missing or invalid).</summary>
    public static List<BankItem> LoadImitated(string? overridePath = null)
    {
        lock (_sharedLock)
        {
            if (DataFolder() is not { } folder) return [];
            string path = overridePath ?? Path.Combine(folder, "imitated_glyphs_gs04.json");
            var info = new FileInfo(path);
            if (!info.Exists) return [];
            string key = path + "|" + info.LastWriteTimeUtc.Ticks + "|" + info.Length;
            if (_imitated is { } hit && hit.Key == key) return hit.Items;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schema", out var s) || s.GetString() != "duplexscanpdf.glyphsense.imitated.gs04")
                    return [];
                var items = root.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array
                    ? ParseItems(arr, it => it.ValueKind == JsonValueKind.Object && it.TryGetProperty("provenance", out var p) &&
                        p.ValueKind == JsonValueKind.String && p.GetString() == Imitated &&
                        it.TryGetProperty("strokes", out var st) && st.ValueKind == JsonValueKind.Array && st.GetArrayLength() > 0)
                    : [];
                _imitated = (key, items);
                return items;
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or KeyNotFoundException) { return []; }
        }
    }

    /// <summary>shared_bank(synthetic, imitated, confirmed): null when the bank file is missing or invalid.</summary>
    public static AuthorBank? Shared(int? synthetic = null, IEnumerable<string>? imitated = null,
        (string Key, IReadOnlyList<BankItem> Items)? confirmed = null)
    {
        int n = synthetic ?? SyntheticPerTemplate;
        var chars = (imitated ?? []).Where(c => Py.Len(c) == 1).Distinct(StringComparer.Ordinal).Order(Py.Order).ToArray();
        string? ckey = confirmed?.Key;
        var citems = confirmed?.Items ?? [];
        string? path = BankPath();
        string key = (path ?? "") + "\u0001" + n + "\u0001" + string.Concat(chars) + "\u0001" + (ckey ?? "\u0000");
        List<BankItem> extra = [];
        if (chars.Length > 0)
        {
            var wanted = chars.ToHashSet(StringComparer.Ordinal);
            extra = LoadImitated().Where(it => wanted.Contains(it.Char)).ToList();
        }
        lock (_sharedLock)
        {
            if (_shared.TryGetValue(key, out var hit)) return hit;
            AuthorBank? bank = null;
            try
            {
                if (path is null || !File.Exists(path)) throw new FileNotFoundException("author bank");
                var items = BaseItems(path).ToList();
                if (n > 0)
                {
                    string skey = path + "|" + n;
                    if (_synth is not { } s || s.Key != skey) _synth = (skey, Synth03.Synthesize(BaseItems(path), n, 0));
                    items.AddRange(_synth.Value.Items);
                }
                items.AddRange(extra);
                items.AddRange(citems);
                bank = new AuthorBank(items, n > 0 ? 2 : 0);
                if (n > 0) bank.ShortlistOverride = SingleShortlistK;
            }
            catch (Exception e) when (e is IOException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or UnauthorizedAccessException)
            {
                bank = null;
            }
            _shared[key] = bank;
            if (chars.Length > 0 || ckey is not null)
            {
                _sharedLists.Add(key);
                while (_sharedLists.Count > 4) { _shared.TryRemove(_sharedLists[0], out _); _sharedLists.RemoveAt(0); }
            }
            return bank;
        }
    }

    /// <summary>bank_available(path, wait=False): never builds and never waits for a build in progress (S5.2d, D1: no
    /// lock, as Tk V0.9.16). True when a bank for this file is already built, or the file exists.</summary>
    public static bool AvailableNoWait(string? path = null)
    {
        path ??= BankPath();
        if (path is null) return false;
        var built = _shared.Where(kv => kv.Key.StartsWith(path + "\u0001", StringComparison.Ordinal)).Select(kv => kv.Value).ToList();
        if (built.Count > 0) return built.Any(b => b is not null);
        try { return File.Exists(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Tests (T283): the lock a bank build holds.</summary>
    internal static object SharedLockForTests => _sharedLock;

    /// <summary>AuthorBank._matrix(): every item's shortlist vector, built ahead (the board's warm-up).</summary>
    public void BuildVectors()
    {
        foreach (var it in Items) _ = it.Vector;
    }

    /// <summary>Drops the shared banks (after memory changes, as the Python service was recycled under E7).</summary>
    public static void ClearShared()
    {
        lock (_sharedLock) { _shared.Clear(); _sharedLists.Clear(); }
    }

    /// <summary>Tests (T217's E3 measure): drops every cached bank, template list and synthesis, as a new process has none.</summary>
    internal static void ForgetAll()
    {
        lock (_sharedLock) { _shared.Clear(); _sharedLists.Clear(); _base = null; _synth = null; _imitated = null; }
    }
}
