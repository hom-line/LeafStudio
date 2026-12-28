using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Leaf.Contracts;

namespace Leaf.Agents;

/// <summary>H2 A: reads and checks a <c>leaf.plan/1</c> plan. Whoever wrote it (a person, a planner, a model), it is
/// checked the same way and stays data: unknown fields, cycles, a dependency that does not exist, a <c>node:</c> input
/// on a node not depended on, more than <see cref="MaxNodes"/> nodes or more than <see cref="MaxBytes"/> are refused
/// with PLAN_INVALID and the place of the first problem.</summary>
public static partial class Plan
{
    /// <summary>S6.14 J4 A (the user agreed 2026-12-02): 40, so that an OCR run of 20 pages (two nodes a page) fits.</summary>
    public const int MaxNodes = 40;
    public const int MaxBytes = 64 * 1024;
    public const int MaxInputs = 32;

    [GeneratedRegex("^[a-z][a-z0-9_-]{0,39}$")]
    internal static partial Regex NodeName();

    [GeneratedRegex("^node:([a-z][a-z0-9_-]{0,39}):([0-9]{1,2})$")]
    private static partial Regex NodeRef();

    [GeneratedRegex("^artifact:[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$")]
    private static partial Regex ArtifactRef();

    private sealed class Bad(string where) : Exception(where);

    private static readonly string[] PlanKeys = ["schema", "nodes"];
    private static readonly string[] NodeKeys = ["id", "tool", "version", "inputs", "parameters", "depends_on", "expect"];
    private static readonly string[] ExpectKeys = ["outputs", "media_types", "min_bytes", "max_bytes", "review"];

    public static Result<WorkflowPlan> Parse(string? json)
    {
        try
        {
            if (json is null) throw new Bad("json");
            if (Encoding.UTF8.GetByteCount(json) > MaxBytes) throw new Bad("size");
            JsonNode? root;
            try { root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { MaxDepth = 16 }); }
            catch (JsonException) { throw new Bad("json"); }
            if (root is not JsonObject o) throw new Bad("json");
            Keys(o, PlanKeys, "");
            if (Str(o, "schema", "") != WorkflowPlan.Schema) throw new Bad("schema");
            if (o["nodes"] is not JsonArray list || list.Count is 0 or > MaxNodes) throw new Bad("nodes");
            var nodes = new List<PlanNode>();
            for (int i = 0; i < list.Count; i++) nodes.Add(Node(list[i], "nodes[" + I(i) + "]."));
            var ids = nodes.Select(n => n.Id).ToList();
            if (ids.Distinct(StringComparer.Ordinal).Count() != ids.Count) throw new Bad("nodes.id");
            for (int i = 0; i < nodes.Count; i++)
            {
                string at = "nodes[" + I(i) + "].";
                foreach (var d in nodes[i].DependsOn)
                    if (!ids.Contains(d) || d == nodes[i].Id) throw new Bad(at + "depends_on");
                foreach (var r in nodes[i].Inputs)
                {
                    var m = NodeRef().Match(r);
                    if (!m.Success) continue;
                    var from = nodes.FirstOrDefault(n => n.Id == m.Groups[1].Value);
                    int n = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                    if (from is null || !nodes[i].DependsOn.Contains(from.Id)) throw new Bad(at + "inputs");
                    if (from.Expect.Outputs is not { } count || n >= count) throw new Bad(at + "inputs");
                }
            }
            if (Cycle(nodes) is { } c) throw new Bad("nodes[" + I(c) + "].depends_on");
            var canonical = Canonical(nodes);
            string text = canonical.ToJsonString();
            return Result<WorkflowPlan>.Success(new WorkflowPlan(nodes, text, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))));
        }
        catch (Bad b) { return Result<WorkflowPlan>.Fail(LeafErrors.PlanInvalid, b.Message); }
    }

    /// <summary>Nodes whose dependencies all come before them, in plan order, until none is left (Kahn); the index of
    /// a node on a cycle, or null.</summary>
    private static int? Cycle(IReadOnlyList<PlanNode> nodes)
    {
        var done = new HashSet<string>(StringComparer.Ordinal);
        bool moved = true;
        while (moved)
        {
            moved = false;
            foreach (var n in nodes)
                if (!done.Contains(n.Id) && n.DependsOn.All(done.Contains)) { done.Add(n.Id); moved = true; }
        }
        for (int i = 0; i < nodes.Count; i++)
            if (!done.Contains(nodes[i].Id)) return i;
        return null;
    }

    private static PlanNode Node(JsonNode? node, string at)
    {
        if (node is not JsonObject o) throw new Bad(at.TrimEnd('.'));
        Keys(o, NodeKeys, at);
        string id = Str(o, "id", at);
        if (!NodeName().IsMatch(id)) throw new Bad(at + "id");
        string tool = Str(o, "tool", at), version = Str(o, "version", at);
        if (tool.Length is 0 or > 64 || version.Length is 0 or > 32) throw new Bad(at + "tool");
        var inputs = Strings(o, "inputs", at, MaxInputs);
        foreach (var r in inputs)
            if (!ArtifactRef().IsMatch(r) && !NodeRef().IsMatch(r)) throw new Bad(at + "inputs");
        if (inputs.Distinct(StringComparer.Ordinal).Count() != inputs.Count) throw new Bad(at + "inputs");
        var parameters = o["parameters"] switch
        {
            null => new JsonObject(),
            JsonObject p => (JsonObject)p.DeepClone(),
            _ => throw new Bad(at + "parameters"),
        };
        var depends = Strings(o, "depends_on", at, MaxNodes);
        if (depends.Distinct(StringComparer.Ordinal).Count() != depends.Count) throw new Bad(at + "depends_on");
        return new PlanNode(id, tool, version, inputs, parameters, depends, Expect(o["expect"], at + "expect."));
    }

    private static Expectation Expect(JsonNode? node, string at)
    {
        if (node is null) return new Expectation();
        if (node is not JsonObject o) throw new Bad(at.TrimEnd('.'));
        Keys(o, ExpectKeys, at);
        int? outputs = o["outputs"] is null ? null : (int)Long(o, "outputs", at, 0, 32);
        IReadOnlyList<string>? types = o["media_types"] is null ? null : Strings(o, "media_types", at, 32);
        if (types is { Count: 0 } || (types is not null && types.Any(t => t.Length is 0 or > 100))) throw new Bad(at + "media_types");
        long min = o["min_bytes"] is null ? 1 : Long(o, "min_bytes", at, 0, Expectation.Limit);
        long max = o["max_bytes"] is null ? Expectation.Limit : Long(o, "max_bytes", at, 0, Expectation.Limit);
        if (min > max) throw new Bad(at + "min_bytes");
        bool review = o["review"] switch
        {
            null => false,
            JsonValue v when v.GetValueKind() is JsonValueKind.True or JsonValueKind.False => v.GetValue<bool>(),
            _ => throw new Bad(at + "review"),
        };
        return new Expectation(outputs, types, min, max, review);
    }

    private static JsonObject Canonical(IReadOnlyList<PlanNode> nodes) => new()
    {
        ["schema"] = WorkflowPlan.Schema,
        ["nodes"] = new JsonArray([.. nodes.Select(n => (JsonNode)new JsonObject
        {
            ["id"] = n.Id,
            ["tool"] = n.ToolId,
            ["version"] = n.ToolVersion,
            ["inputs"] = Array(n.Inputs),
            ["parameters"] = Leaf.Search.CacheKey.Canonical(n.Parameters),
            ["depends_on"] = Array(n.DependsOn),
            ["expect"] = new JsonObject
            {
                ["outputs"] = n.Expect.Outputs,
                ["media_types"] = n.Expect.MediaTypes is null ? null : Array(n.Expect.MediaTypes),
                ["min_bytes"] = n.Expect.MinBytes,
                ["max_bytes"] = n.Expect.MaxBytes,
                ["review"] = n.Expect.Review,
            },
        })]),
    };

    private static JsonArray Array(IEnumerable<string> items) => new([.. items.Select(s => (JsonNode?)JsonValue.Create(s))]);

    private static void Keys(JsonObject o, string[] allowed, string at)
    {
        foreach (var (key, _) in o)
            if (!allowed.Contains(key)) throw new Bad(at + key);
    }

    private static string Str(JsonObject o, string name, string at) =>
        o[name] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : throw new Bad(at + name);

    private static long Long(JsonObject o, string name, string at, long min, long max) =>
        o[name] is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<long>(out long n) && n >= min && n <= max
            ? n : throw new Bad(at + name);

    private static List<string> Strings(JsonObject o, string name, string at, int max)
    {
        if (o[name] is null) return [];
        if (o[name] is not JsonArray a || a.Count > max) throw new Bad(at + name);
        var list = new List<string>();
        foreach (var item in a)
            list.Add(item is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : throw new Bad(at + name));
        return list;
    }

    private static string I(int i) => i.ToString(CultureInfo.InvariantCulture);
}
