using System.Text.Json;
using Avalonia.Media;
using DuplexScanPDF.Notes.Index;

namespace DuplexScanPDF.Notes.UI.ViewModels;

/// <summary>S6.83j (J1-J5): one colour group of the relationship graph. <see cref="Shape"/> is 0-9 (J3: a shape per
/// group, so a group can be told without its colour); "other" is drawn as a plain circle.</summary>
public sealed record GraphCategoryInfo(string Key, string Label, int Count, Color Color, int Shape, bool Hidden, bool IsOther, bool IsCustom)
{
    public IBrush Brush => new SolidColorBrush(Color);
}

/// <summary>What the surface needs to colour the nodes: each note's group (an index into <see cref="Items"/>).</summary>
public sealed class GraphPalette
{
    public required IReadOnlyDictionary<Guid, int> Of { get; init; }
    public required GraphCategoryInfo[] Items { get; init; }
    /// <summary>The groups folded into "other" (J2): key, label, notes.</summary>
    public required (string Key, string Label, int Count)[] OtherMembers { get; init; }
    public int HiddenCount => Items.Count(i => i.Hidden);
    public bool IsHidden(Guid id) => Of.TryGetValue(id, out int c) && Items[c].Hidden;
    public static readonly GraphPalette Empty = new() { Of = new Dictionary<Guid, int>(), Items = [], OtherMembers = [] };
}

/// <summary>S6.83j J5 A: the colours and hidden groups, kept in the notes centre's data folder (graph_colors.json),
/// keyed by the folder path: a renamed or moved folder gets its default colour back.</summary>
public sealed class GraphColorSettings
{
    public Dictionary<string, string> Colors { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Hidden { get; set; } = [];

    public static GraphColorSettings Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new();
            var s = JsonSerializer.Deserialize<GraphColorSettings>(File.ReadAllText(path)) ?? new();
            return new GraphColorSettings
            {
                Colors = new Dictionary<string, string>(s.Colors.Where(kv => GraphCategories.ParseColor(kv.Value) is not null), StringComparer.OrdinalIgnoreCase),
                Hidden = s.Hidden.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            };
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, path, true);
    }
}

/// <summary>S6.83j J1 A: a note's group is the first folder under its notes folder ("(top level)" for notes directly in
/// it; with several notes folders the label says which). J2 A: the 10 groups with the most notes get the 10 colours and
/// shapes, the rest are "other" unless the user gave one a colour.</summary>
public static class GraphCategories
{
    public const int Main = 10;
    public const string OtherKey = "*other*";

    /// <summary>The 10 group colours (readable on the light and the dark page; told apart by shape as well, J3).</summary>
    public static readonly string[] Colors10 =
        ["#2F7FD8", "#E0861A", "#1E9E6A", "#D64C8E", "#8A5CD6", "#D64545", "#0F9BB0", "#7A9A1E", "#B8762E", "#5B6BD8"];

    /// <summary>J4 A: the 12 colours of the picker.</summary>
    public static readonly string[] Picker12 = [.. Colors10, "#6B7785", "#9C6B4E"];

    public static readonly Color OtherColor = Color.Parse("#8E959E");

    public static Color? ParseColor(string? hex)
    {
        if (hex is null) return null;
        string h = hex.Trim();
        if (!h.StartsWith('#')) h = "#" + h;
        if (h.Length != 7 || !h.Skip(1).All(Uri.IsHexDigit)) return null;
        return Color.TryParse(h, out var c) ? c : null;
    }

    public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public static (string Key, string Sub) KeyOf(NoteIndexEntry e)
    {
        string root = e.Root.TrimEnd('\\', '/');
        string sub = "";
        string? dir = Path.GetDirectoryName(e.Path);
        if (dir is not null && root.Length > 0)
        {
            string rel = Path.GetRelativePath(root, dir);
            if (rel != "." && !rel.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(rel))
                sub = rel.Split('\\', '/')[0];
        }
        return (root + "|" + sub, sub);
    }

    public static GraphPalette Build(IEnumerable<NoteIndexEntry> entries, GraphColorSettings settings, Func<string, string> tx)
    {
        var list = entries.ToList();
        var roots = list.Select(e => e.Root.TrimEnd('\\', '/')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var groups = new Dictionary<string, (string Label, List<Guid> Ids)>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in list)
        {
            var (key, sub) = KeyOf(e);
            if (!groups.TryGetValue(key, out var g))
            {
                string name = sub.Length > 0 ? sub : tx("graph.cat.top");
                if (roots.Count > 1) name = (Path.GetFileName(e.Root.TrimEnd('\\', '/')) is { Length: > 0 } r ? r : e.Root) + "／" + name;
                groups[key] = g = (name, []);
            }
            g.Ids.Add(e.DocumentId);
        }
        var ordered = groups.OrderByDescending(kv => kv.Value.Ids.Count).ThenBy(kv => kv.Value.Label, StringComparer.Ordinal).ToList();
        var items = new List<GraphCategoryInfo>();
        var of = new Dictionary<Guid, int>();
        var other = new List<(string, string, int)>();
        var otherIds = new List<Guid>();
        bool hidden(string key) => settings.Hidden.Contains(key, StringComparer.OrdinalIgnoreCase);
        for (int rank = 0; rank < ordered.Count; rank++)
        {
            var (key, (label, ids)) = (ordered[rank].Key, ordered[rank].Value);
            var custom = settings.Colors.TryGetValue(key, out var hex) ? ParseColor(hex) : null;
            if (rank >= Main && custom is null)
            {
                other.Add((key, label, ids.Count));
                otherIds.AddRange(ids);
                continue;
            }
            int index = items.Count;
            var color = custom ?? Color.Parse(Colors10[rank]);
            items.Add(new GraphCategoryInfo(key, label, ids.Count, color, index % Main, hidden(key), false, custom is not null));
            foreach (var id in ids) of[id] = index;
        }
        if (otherIds.Count > 0)
        {
            int index = items.Count;
            var custom = settings.Colors.TryGetValue(OtherKey, out var hex) ? ParseColor(hex) : null;
            items.Add(new GraphCategoryInfo(OtherKey, tx("graph.cat.other"), otherIds.Count, custom ?? OtherColor, -1, hidden(OtherKey), true, custom is not null));
            foreach (var id in otherIds) of[id] = index;
        }
        return new GraphPalette { Of = of, Items = [.. items], OtherMembers = [.. other] };
    }
}
