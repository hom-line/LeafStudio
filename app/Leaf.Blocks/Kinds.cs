using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Leaf.Contracts;

namespace Leaf.Blocks;

/// <summary>S6.5 B4, B5 A: the 13 block kinds of this stage and the check of each one's data (schema version 1).
/// Pure: it only answers. References to artifacts, sources and tasks are checked by <see cref="NoteStore"/>.</summary>
public static partial class BlockKinds
{
    public const int Version = 1;
    public const int MaxText = 100_000;
    public const int MaxTableColumns = 200;
    public const int MaxTableRows = 10_000;
    public const int MaxCell = 10_000;
    public const int MaxListItems = 1000;
    public const int MaxGraphNodes = 2000;
    public const int MaxProvenance = 32;
    private const int MaxLocatorBytes = 4096;

    public static readonly IReadOnlyList<string> Known =
    [
        "paragraph", "heading", "list", "quote", "table", "code", "formula", "image", "audio", "svg", "source_embed", "task_card", "graph",
    ];

    [GeneratedRegex("^(artifact|source|task):[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$")]
    internal static partial Regex RefPattern();

    [GeneratedRegex("^[A-Za-z0-9+/=_-]+$")]
    private static partial Regex Base64Like();

    [GeneratedRegex("^[a-z0-9][a-z0-9+#._-]{0,31}$")]
    internal static partial Regex LanguageId();

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex GraphId();

    private sealed class Bad(string field) : Exception(field)
    {
        public string Field { get; } = field;
    }

    /// <summary>Null when the block is a known kind, version 1, with valid data; otherwise BLOCK_INVALID naming the
    /// first bad field.</summary>
    public static Failure? Validate(NoteBlock block)
    {
        try
        {
            if (block is null || block.Data is null) throw new Bad("block");
            if (block.Id == Guid.Empty) throw new Bad("block_id");
            if (!Known.Contains(block.Kind)) throw new Bad("kind");
            if (block.SchemaVersion != Version) throw new Bad("schema_version");
            var refs = block.ProvenanceRefs ?? [];
            if (refs.Count > MaxProvenance || refs.Distinct().Count() != refs.Count) throw new Bad("provenance_refs");
            foreach (string r in refs)
                if (r is null || !RefPattern().IsMatch(r) || r.StartsWith("task:", StringComparison.Ordinal)) throw new Bad("provenance_ref");
            if (LeafJson.SecretField(block.Data, "") is { } secret) throw new Bad("secret_field:" + secret);
            NoEmbeddedContent(block.Data);
            var d = new Fields(block.Data);
            switch (block.Kind)
            {
                case "paragraph":
                    d.Marks([d.Text("text", MaxText)!.Length]);
                    break;
                case "heading":
                    d.Marks([d.Text("text", 1000, required: true, nonEmpty: true)!.Length]);
                    d.Int("level", 1, 6, required: true);
                    break;
                case "list":
                    d.Bool("ordered", required: true);
                    var items = d.Array("items", 1, MaxListItems);
                    foreach (var item in items) if (item is not JsonValue v || !v.TryGetValue<string>(out var s) || s.Length > MaxCell) throw new Bad("items");
                    d.Marks(items.Select(item => item!.GetValue<string>().Length).ToArray(), list: true);
                    break;
                case "quote":
                    d.Marks([d.Text("text", MaxText)!.Length]);
                    d.Text("cite", 1000, required: false);
                    break;
                case "table":
                    Table(d);
                    break;
                case "code":
                    d.Text("text", MaxText);
                    if (d.Text("language", 32, required: false) is { } lang && !LanguageId().IsMatch(lang)) throw new Bad("language");
                    if (d.Text("filename", 255, required: false) is { } name && (name.Length == 0 || name.IndexOfAny(['/', '\\', ':']) >= 0)) throw new Bad("filename");
                    break;
                case "formula":
                    d.Text("latex", 10_000, required: true, nonEmpty: true);
                    d.Bool("display", required: false);
                    break;
                case "image":
                    d.Ref("artifact_ref", "artifact");
                    d.Text("alt", 1000, required: true);
                    if (d.Object("crop", required: false) is { } crop)
                    {
                        var c = new Fields(crop);
                        foreach (string k in new[] { "x", "y", "w", "h" }) c.Number(k, 0, 1_000_000, required: true);
                        c.Done();
                    }
                    break;
                case "audio":
                    d.Ref("artifact_ref", "artifact");
                    long? start = d.Long("start_ms", 0, 86_400_000L * 7, required: false), end = d.Long("end_ms", 0, 86_400_000L * 7, required: false);
                    if (start is { } a && end is { } b && a >= b) throw new Bad("end_ms");
                    break;
                case "svg":
                    d.Ref("artifact_ref", "artifact");
                    d.Text("alt", 1000, required: false);
                    break;
                case "source_embed":
                    d.Ref("source_ref", "source");
                    if (d.Object("locator", required: false) is { } locator && locator.ToJsonString().Length > MaxLocatorBytes) throw new Bad("locator");
                    break;
                case "task_card":
                    d.Ref("task_ref", "task");                 // the task's state is read live, never stored here (TASK-01)
                    break;
                case "graph":
                    Graph(d);
                    break;
            }
            d.Done();
            return null;
        }
        catch (Bad bad) { return new Failure(LeafErrors.BlockInvalid, block?.Kind + "." + bad.Field); }
        catch (Exception e) when (e is InvalidOperationException or FormatException or JsonException)
        {
            return new Failure(LeafErrors.BlockInvalid, block?.Kind + ".type");
        }
    }

    /// <summary>The distinct note IDs referenced by this block's inline marks.</summary>
    public static IEnumerable<Guid> NoteLinks(NoteBlock block) =>
        NoteMarks(block).Select(mark => mark.Note).Distinct();

    internal static IEnumerable<(int Item, int Start, int End, Guid Note)> NoteMarks(NoteBlock block)
    {
        if (block.IsUnknown || block.Kind is not ("paragraph" or "heading" or "list" or "quote")
            || block.Data["marks"] is not JsonArray marks) yield break;
        foreach (var mark in marks.OfType<JsonObject>())
        {
            if (mark["kind"] is JsonValue kind && kind.TryGetValue<string>(out var name) && name == "note"
                && mark["note_id"] is JsonValue target && target.TryGetValue<string>(out var id) && TryNoteId(id, out var note)
                && TryReadInt(mark["start"], out int from)
                && TryReadInt(mark["end"], out int to))
            {
                if (block.Kind != "list") yield return (0, from, to, note);
                else if (TryReadInt(mark["item"], out int index))
                    yield return (index, from, to, note);
            }
        }
    }

    internal static bool TryReadInt(JsonNode? node, out int number)
    {
        number = 0;
        if (node is not JsonValue value) return false;
        if (value.TryGetValue<int>(out number)) return true;
        if (!value.TryGetValue<long>(out long wide) || wide is < int.MinValue or > int.MaxValue) return false;
        number = (int)wide;
        return true;
    }

    private static bool TryNoteId(string? text, out Guid id) =>
        Guid.TryParseExact(text, "D", out id) && text == id.ToString("D");

    /// <summary>Every artifact, source and task a block refers to (its fields and its provenance).</summary>
    public static IEnumerable<(string Kind, Guid Id)> References(NoteBlock block)
    {
        if (block.IsUnknown) yield break;
        foreach (string field in new[] { "artifact_ref", "source_ref", "task_ref" })
            if (block.Data[field] is JsonValue v && v.TryGetValue<string>(out var text) && Split(text) is { } r) yield return r;
        foreach (string text in block.ProvenanceRefs ?? [])
            if (Split(text) is { } r) yield return r;
    }

    internal static (string Kind, Guid Id)? Split(string text)
    {
        if (!RefPattern().IsMatch(text)) return null;
        int colon = text.IndexOf(':');
        return (text[..colon], Guid.Parse(text[(colon + 1)..]));
    }

    // ------------------------------------------------------------------ kinds with structure

    private static void Table(Fields d)
    {
        var columns = d.Array("columns", 1, MaxTableColumns);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var col in columns)
        {
            if (col is not JsonObject o) throw new Bad("columns");
            var c = new Fields(o);
            string name = c.Text("name", 200, required: true, nonEmpty: true)!;
            if (!names.Add(name)) throw new Bad("columns.name");
            if (c.Text("type", 16, required: false) is { } type && type is not ("text" or "number" or "date")) throw new Bad("columns.type");
            c.Done();
        }
        var rows = d.Array("rows", 0, MaxTableRows);
        foreach (var row in rows)
        {
            if (row is not JsonArray cells || cells.Count != columns.Count) throw new Bad("rows.width");
            foreach (var cell in cells)
                if (cell is not JsonValue v || !v.TryGetValue<string>(out var s) || s.Length > MaxCell) throw new Bad("rows.cell");
        }
    }

    /// <summary>GraphIR (V5.5 section 16): unique node and edge IDs, every edge between existing nodes; a mind map is
    /// one tree (one root, every other node has one parent, no cycle).</summary>
    private static void Graph(Fields d)
    {
        string layout = d.Text("layout", 16, required: true)!;
        if (layout is not ("mindmap" or "flowchart")) throw new Bad("layout");
        var nodes = d.Array("nodes", 1, MaxGraphNodes);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var n in nodes)
        {
            if (n is not JsonObject o) throw new Bad("nodes");
            var f = new Fields(o);
            string id = f.Text("id", 64, required: true)!;
            if (!GraphId().IsMatch(id) || !ids.Add(id)) throw new Bad("nodes.id");
            f.Text("label", 1000, required: true);
            if (f.Text("shape", 16, required: false) is { } shape && shape is not ("box" or "round" or "diamond" or "circle")) throw new Bad("nodes.shape");
            if (f.Object("position", required: false) is { } pos)
            {
                var p = new Fields(pos);
                p.Number("x", -1_000_000, 1_000_000, required: true);
                p.Number("y", -1_000_000, 1_000_000, required: true);
                p.Done();
            }
            f.Done();
        }
        var edges = d.Array("edges", 0, MaxGraphNodes * 4);
        var edgeIds = new HashSet<string>(StringComparer.Ordinal);
        var parents = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in edges)
        {
            if (e is not JsonObject o) throw new Bad("edges");
            var f = new Fields(o);
            string id = f.Text("id", 64, required: true)!;
            if (!GraphId().IsMatch(id) || !edgeIds.Add(id)) throw new Bad("edges.id");
            string from = f.Text("from", 64, required: true)!, to = f.Text("to", 64, required: true)!;
            if (!ids.Contains(from) || !ids.Contains(to)) throw new Bad("edges.dangling");
            f.Text("label", 1000, required: false);
            f.Done();
            if (layout == "mindmap")
            {
                if (from == to || !parents.TryAdd(to, from)) throw new Bad("mindmap.parent");
            }
        }
        if (layout != "mindmap") return;
        var roots = ids.Where(id => !parents.ContainsKey(id)).ToList();
        if (roots.Count != 1) throw new Bad("mindmap.root");
        foreach (string id in ids)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (string at = id; parents.TryGetValue(at, out var up); at = up)
                if (!seen.Add(at)) throw new Bad("mindmap.cycle");
        }
    }

    /// <summary>No file content inside a note (V5.5 section 6: no base64 images or audio): a data: URI or a long
    /// base64 string anywhere is refused; media are artifact references.
    /// S6.16 (the user, 2026-12-02: 幫我修改): only what really is file content. A data: URI is <c>data:</c>, an optional
    /// media type and parameters, then a comma (RFC 2397), so "Data: 2026" is text. A long base64 string must decode and
    /// use more than one character, so a line of 512 dashes or a long word is text.</summary>
    private static void NoEmbeddedContent(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (_, v) in o) NoEmbeddedContent(v);
                break;
            case JsonArray a:
                foreach (var v in a) NoEmbeddedContent(v);
                break;
            case JsonValue v when v.TryGetValue<string>(out var s):
                if (DataUri().IsMatch(s) || IsBase64Content(s))
                    throw new Bad("embedded_content");
                break;
        }
    }

    [GeneratedRegex(@"^\s*data:(?:[a-z0-9!#$&^_.+-]+/[a-z0-9!#$&^_.+-]+)?(?:;[a-z0-9!#$&^_.+=-]+)*,", RegexOptions.IgnoreCase)]
    private static partial Regex DataUri();

    /// <summary>At least 512 characters of base64 (or base64url) with a letter or digit in them, that decode. A
    /// separator line (only -, _, =, + or /) is text.</summary>
    internal static bool IsBase64Content(string s)
    {
        if (s.Length < 512 || !Base64Like().IsMatch(s) || !s.Any(char.IsAsciiLetterOrDigit)) return false;
        string body = s.TrimEnd('=').Replace('-', '+').Replace('_', '/');
        string padded = body + new string('=', (4 - body.Length % 4) % 4);
        return Convert.TryFromBase64String(padded, new byte[padded.Length], out _);
    }

    // ------------------------------------------------------------------ reading fields

    /// <summary>Reads a data object's fields; <see cref="Done"/> refuses any field that was not read (version 1 has
    /// no extra fields).</summary>
    private sealed class Fields(JsonObject o)
    {
        private readonly HashSet<string> _read = new(StringComparer.Ordinal);

        private JsonNode? Get(string name, bool required)
        {
            _read.Add(name);
            if (!o.TryGetPropertyValue(name, out var node) || node is null)
            {
                if (required) throw new Bad(name);
                return null;
            }
            return node;
        }

        public string? Text(string name, int max, bool required = true, bool nonEmpty = false)
        {
            var n = Get(name, required);
            if (n is null) return null;
            if (n is not JsonValue v || !v.TryGetValue<string>(out var s) || s.Length > max || (nonEmpty && s.Trim().Length == 0)) throw new Bad(name);
            return s;
        }

        public int Int(string name, int min, int max, bool required)
        {
            var node = Get(name, required);
            if (node is null) return 0;
            if (!TryReadInt(node, out int number) || number < min || number > max) throw new Bad(name);
            return number;
        }

        public long? Long(string name, long min, long max, bool required)
        {
            var n = Get(name, required);
            if (n is null) return null;
            if (n is not JsonValue v || !v.TryGetValue<long>(out var x) || x < min || x > max) throw new Bad(name);
            return x;
        }

        public double? Number(string name, double min, double max, bool required)
        {
            var n = Get(name, required);
            if (n is null) return null;
            if (n is not JsonValue v || !v.TryGetValue<double>(out var x) || double.IsNaN(x) || x < min || x > max) throw new Bad(name);
            return x;
        }

        public bool? Bool(string name, bool required)
        {
            var n = Get(name, required);
            if (n is null) return null;
            if (n is not JsonValue v || !v.TryGetValue<bool>(out var x)) throw new Bad(name);
            return x;
        }

        public JsonArray Array(string name, int min, int max)
        {
            var n = Get(name, true);
            if (n is not JsonArray a || a.Count < min || a.Count > max) throw new Bad(name);
            return a;
        }

        public JsonObject? Object(string name, bool required)
        {
            var n = Get(name, required);
            if (n is null) return null;
            return n as JsonObject ?? throw new Bad(name);
        }

        public void Ref(string name, string kind)
        {
            string text = Text(name, 80)!;
            if (!RefPattern().IsMatch(text) || !text.StartsWith(kind + ":", StringComparison.Ordinal)) throw new Bad(name);
        }

        /// <summary>Optional inline marks over UTF-16 text offsets, grouped per item in a list.</summary>
        public void Marks(int[] lengths, bool list = false)
        {
            const string name = "marks";
            var n = Get(name, false);
            if (n is null) return;
            if (n is not JsonArray a || a.Count > 1000) throw new Bad(name);
            var links = new List<(int Item, int Start, int End)>();
            try
            {
                foreach (var m in a)
                {
                    if (m is not JsonObject mo) throw new Bad(name);
                    var f = new Fields(mo);
                    int item = 0;
                    if (list && (!TryReadInt(f.Get("item", true), out item) || item < 0 || item >= lengths.Length))
                        throw new Bad(name);
                    if (!TryReadInt(f.Get("start", true), out int start)
                        || !TryReadInt(f.Get("end", true), out int end) || start < 0 || start >= end || end > lengths[item])
                        throw new Bad(name);
                    switch (f.Text("kind", 16))
                    {
                        case "note":
                            if (!TryNoteId(f.Text("note_id", 36), out _)) throw new Bad(name);
                            links.Add((item, start, end));
                            break;
                        case "bold": case "italic": case "code": case "underline":
                            break;
                        default:
                            throw new Bad(name);
                    }
                    f.Done();
                }
            }
            catch (Bad) { throw new Bad(name); }

            int previousItem = -1;
            int previousEnd = 0;
            foreach (var link in links.OrderBy(link => link.Item).ThenBy(link => link.Start))
            {
                if (link.Item == previousItem && link.Start < previousEnd) throw new Bad(name);
                previousItem = link.Item;
                previousEnd = link.End;
            }
        }

        public void Done()
        {
            foreach (var (key, _) in o)
                if (!_read.Contains(key)) throw new Bad("unknown_field:" + key);
        }
    }
}
