using System.Text;
using System.Text.Json;
using P = (double X, double Y);

namespace DuplexScanPDF.Dsp.Handwriting;

/// <summary>glyphsense_confirmed_gs07: characters learned from lines the user confirmed (local file only).</summary>
internal static class ConfirmedStore
{
    public const string FileName = "glyphsense_confirmed_templates.json";
    private const string Schema = "duplexscanpdf.glyphsense.confirmed-templates.gs07";
    private const int PerChar = 3, MaxItems = 2000;
    private const double Size = .18;
    private static readonly P Centre = (.48, .49);
    private static readonly object Lock = new();
    private static (string Key, List<Entry> Items)? _cache;

    /// <summary>One stored item: the raw JSON object (written back as it was read) and the bank item made from it.</summary>
    public sealed record Entry(Dictionary<string, object?> Raw, BankItem Item);

    private static bool IsHanzi(string ch) => Py.Len(ch) == 1 && Py.InHanziRange(ch);

    /// <summary>item_from_ink(char, strokes, canvas_size): board ink of one character -> a bank item (null when unusable).</summary>
    public static Entry? ItemFromInk(string ch, IReadOnlyList<IReadOnlyList<P>> strokes, (int W, int H) canvas)
    {
        if (!IsHanzi(ch)) return null;
        double w = canvas.W, h = canvas.H, longest = Math.Max(canvas.W, canvas.H);
        var pts = strokes.Where(s => s.Count > 0).Select(s => s.Select(p => (p.X * w / longest, p.Y * h / longest)).ToArray()).ToArray();
        if (pts.Sum(s => s.Length) == 0) return null;
        double x0 = pts.SelectMany(s => s).Min(p => p.Item1), x1 = pts.SelectMany(s => s).Max(p => p.Item1);
        double y0 = pts.SelectMany(s => s).Min(p => p.Item2), y1 = pts.SelectMany(s => s).Max(p => p.Item2);
        double side = Py.Max(x1 - x0, y1 - y0);
        if (side <= 0) return null;
        double k = Size / side, cx = (x0 + x1) / 2, cy = (y0 + y1) / 2;
        var output = pts.Select(s => s.Select(p => (Py.Round(Centre.X + (p.Item1 - cx) * k, 5), Py.Round(Centre.Y + (p.Item2 - cy) * k, 5))).ToArray()).ToArray();
        var all = output.SelectMany(s => s).ToArray();
        double[] box = [all.Min(p => p.Item1), all.Min(p => p.Item2), all.Max(p => p.Item1), all.Max(p => p.Item2)];
        var raw = new Dictionary<string, object?>
        {
            ["char"] = ch, ["category"] = "hanzi", ["variant"] = "confirmed", ["guide"] = "tian",
            ["box"] = box.Cast<object?>().ToList(),
            ["strokes"] = output.Select(s => (object?)s.Select(p => (object?)new List<object?> { p.Item1, p.Item2 }).ToList()).ToList(),
            ["provenance"] = AuthorBank.Confirmed,
        };
        var item = new BankItem
        {
            Char = ch, Category = "hanzi", Variant = "confirmed", Guide = "tian", Provenance = AuthorBank.Confirmed,
            Box = box, Strokes = output.Select(s => s.Select(p => (p.Item1, p.Item2)).ToArray()).ToArray(),
        };
        return new Entry(raw, item);
    }

    private static string PathOf(string root) => Path.Combine(root, FileName);

    private static bool Valid(JsonElement it)
    {
        if (it.ValueKind != JsonValueKind.Object) return false;
        if (!it.TryGetProperty("provenance", out var pv) || pv.ValueKind != JsonValueKind.String || pv.GetString() != AuthorBank.Confirmed) return false;
        if (!it.TryGetProperty("char", out var c) || c.ValueKind != JsonValueKind.String || Py.Len(c.GetString()!) != 1) return false;
        if (!it.TryGetProperty("category", out var cat) || cat.ValueKind != JsonValueKind.String || cat.GetString() != "hanzi") return false;
        if (!it.TryGetProperty("box", out var b) || b.ValueKind != JsonValueKind.Array || b.GetArrayLength() != 4) return false;
        return it.TryGetProperty("strokes", out var s) && s.ValueKind == JsonValueKind.Array && s.GetArrayLength() is >= 1 and <= 256;
    }

    private static BankItem ToItem(JsonElement it) => new()
    {
        Char = it.GetProperty("char").GetString()!, Category = "hanzi",
        Variant = it.TryGetProperty("variant", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "",
        Guide = it.TryGetProperty("guide", out var g) && g.ValueKind == JsonValueKind.String ? g.GetString() : null,
        Provenance = AuthorBank.Confirmed,
        Box = it.GetProperty("box").EnumerateArray().Select(x => x.GetDouble()).ToArray(),
        Strokes = it.GetProperty("strokes").EnumerateArray()
            .Select(s => s.EnumerateArray().Select(p => (p[0].GetDouble(), p[1].GetDouble())).ToArray()).ToArray(),
    };

    /// <summary>load(root): (cache key, items); the key changes whenever the file changes, null when there is no usable file.</summary>
    public static (string? Key, List<Entry> Items) Load(string root)
    {
        string path = PathOf(root);
        var info = new FileInfo(path);
        if (!info.Exists) return (null, []);
        string key = path + "|" + info.LastWriteTimeUtc.Ticks + "|" + info.Length;
        lock (Lock) if (_cache is { } hit && hit.Key == key) return (key, hit.Items);
        List<Entry> items;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
            var rootEl = doc.RootElement;
            if (rootEl.ValueKind != JsonValueKind.Object || !rootEl.TryGetProperty("schema", out var s) ||
                s.ValueKind != JsonValueKind.String || s.GetString() != Schema)
                return (null, []);
            items = [];
            if (rootEl.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var it in arr.EnumerateArray())
                    if (Valid(it)) items.Add(new Entry((Dictionary<string, object?>)PythonJson.FromElement(it)!, ToItem(it)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException
            or KeyNotFoundException or IndexOutOfRangeException or FormatException)
        { return (null, []); }
        lock (Lock) _cache = (key, items);
        return (key, items);
    }

    /// <summary>add(items, root): keeps the newest three per character; returns the characters added.</summary>
    public static string Add(IEnumerable<Entry?> items, string root)
    {
        var added = items.Where(it => it is not null).Select(it => it!).ToList();
        if (added.Count == 0) return "";
        var merged = Load(root).Items.Concat(added).ToList();
        var keep = new List<Entry>(); var count = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = merged.Count - 1; i >= 0; i--)
        {
            var it = merged[i];
            int c = count.GetValueOrDefault(it.Item.Char);
            if (c < PerChar) { keep.Add(it); count[it.Item.Char] = c + 1; }
        }
        keep = keep.Take(MaxItems).Reverse().ToList();
        Write(root, keep.Select(e => e.Raw).ToList());
        return string.Concat(added.Select(it => it.Item.Char));
    }

    /// <summary>The file with these items, written as <see cref="Add"/> writes it (the Tk JSON, D196; S6.83v: the handwriting sync writes
    /// through here too).</summary>
    internal static void Write(string root, IReadOnlyList<Dictionary<string, object?>> raws)
    {
        string path = PathOf(root);
        Directory.CreateDirectory(root);
        string tmp = Path.ChangeExtension(path, ".tmp");
        File.WriteAllText(tmp, PythonJson.Dumps(new Dictionary<string, object?>
        {
            ["schema"] = Schema, ["uploaded"] = false, ["writer"] = "author",
            ["items"] = raws.Select(r => (object?)r).ToList(),
        }), new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>S6.83v: an item as it would come back from the file (for the sync: the raw object, checked as <see cref="Load"/> checks it).</summary>
    internal static Entry? FromRaw(JsonElement it) => Valid(it) ? new Entry((Dictionary<string, object?>)PythonJson.FromElement(it)!, ToItem(it)) : null;

    public static void Forget() { lock (Lock) _cache = null; }
}

/// <summary>glyphsense_mychars_gs04: the user's own list of characters to recognise from imitated glyphs.</summary>
internal static class MyCharsStore
{
    public const string FileName = "glyphsense_my_characters.json";
    private const int MaxChars = 3000;

    private static bool IsHanzi(string ch) => Py.Len(ch) == 1 && Py.InHanziRange(ch);

    private static string Unique(IEnumerable<string> chars)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal); var sb = new StringBuilder();
        foreach (string c in chars) if (seen.Add(c)) sb.Append(c);
        return sb.ToString();
    }

    private static string Head(string text, int n) => string.Concat(Py.Chars(text).Take(n));

    public static string Load(string root)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, FileName), Encoding.UTF8));
            string chars = "";
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("characters", out var c))
                chars = c.ValueKind == JsonValueKind.String ? c.GetString()! : PythonStr(c);
            return Head(Unique(Py.Chars(chars).Where(IsHanzi)), MaxChars);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return ""; }
    }

    // str(value) of a non-string JSON value: only its Hanzi survive is_hanzi, and they appear in the order of the
    // strings (keys and values) inside it; everything else str() adds is ASCII.
    private static string PythonStr(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString()!,
        JsonValueKind.Array => string.Concat(value.EnumerateArray().Select(PythonStr)),
        JsonValueKind.Object => string.Concat(value.EnumerateObject().Select(p => p.Name + PythonStr(p.Value))),
        _ => "",
    };

    /// <summary>add(text, root): adds the Hanzi of text; returns the characters that were new.</summary>
    public static string Add(string text, string root)
    {
        string old = Load(root);
        var oldSet = Py.Chars(old).ToHashSet(StringComparer.Ordinal);
        var fresh = Py.Chars(Unique(Py.Chars(text))).Where(c => IsHanzi(c) && !oldSet.Contains(c)).ToList();
        if (fresh.Count == 0) return "";
        string chars = Head(old + string.Concat(fresh), MaxChars);
        string path = Path.Combine(root, FileName);
        Directory.CreateDirectory(root);
        string tmp = Path.ChangeExtension(path, ".tmp");
        File.WriteAllText(tmp, PythonJson.Dumps(new Dictionary<string, object?> { ["characters"] = chars, ["uploaded"] = false }), new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
        return string.Concat(fresh);
    }
}
