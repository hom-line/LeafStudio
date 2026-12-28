using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Leaf.Contracts;

namespace Leaf.Blocks;

/// <summary>S6.5 B3, B5 A: the stored form of a block document, <c>{"schema":"leaf.note/1","blocks":[...]}</c>, compact
/// JSON. A known block is written as block_id, kind, schema_version, data, provenance_refs; a block this Leaf does
/// not understand is written back exactly as it was read, so a round trip changes no byte.</summary>
public static class DocumentJson
{
    public const string Schema = "leaf.note/1";
    public const int MaxBytes = 1 << 20;
    public const int MaxBlocks = 5000;

    private static readonly string[] BlockFields = ["block_id", "kind", "schema_version", "data", "provenance_refs"];

    public static string Write(BlockDocument document)
    {
        var blocks = new JsonArray();
        foreach (var b in document.Blocks)
            blocks.Add(b.Raw is { } raw ? JsonNode.Parse(raw) : BlockNode(b));
        return new JsonObject { ["schema"] = Schema, ["blocks"] = blocks }.ToJsonString();
    }

    /// <summary>One known block as stored (also what <see cref="NoteStore.CompareRevisions"/> compares).</summary>
    public static string BlockJson(NoteBlock b) => b.Raw ?? BlockNode(b).ToJsonString();

    private static JsonObject BlockNode(NoteBlock b) => new()
    {
        ["block_id"] = b.Id.ToString("D"),
        ["kind"] = b.Kind,
        ["schema_version"] = b.SchemaVersion,
        ["data"] = b.Data.DeepClone(),
        ["provenance_refs"] = new JsonArray([.. (b.ProvenanceRefs ?? []).Select(r => (JsonNode)JsonValue.Create(r)!)]),
    };

    /// <summary>The document, or a failure. A block that is not a known kind at version 1 with exactly the five
    /// fields above is kept as unknown (<see cref="NoteBlock.Raw"/>).</summary>
    public static Result<BlockDocument> Read(string json)
    {
        try
        {
            if (JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { MaxDepth = 64 }) is not JsonObject root
                || root["schema"]?.GetValue<string>() != Schema || root["blocks"] is not JsonArray blocks)
                return Result<BlockDocument>.Fail(LeafErrors.JsonInvalid, "note");
            var list = new List<NoteBlock>();
            foreach (var node in blocks)
            {
                if (node is not JsonObject o) return Result<BlockDocument>.Fail(LeafErrors.JsonInvalid, "block");
                string raw = o.ToJsonString();
                Guid.TryParse(o["block_id"] is JsonValue idv && idv.TryGetValue<string>(out var idText) ? idText : null, out var id);
                string kind = o["kind"] is JsonValue kv && kv.TryGetValue<string>(out var k) ? k : "";
                int version = o["schema_version"] is JsonValue vv && vv.TryGetValue<int>(out var ver) ? ver : 0;
                var data = o["data"] as JsonObject ?? [];
                var refs = o["provenance_refs"] is JsonArray ra
                    ? ra.Select(r => r is JsonValue rv && rv.TryGetValue<string>(out var s) ? s : "").ToList()
                    : [];
                bool plain = BlockKinds.Known.Contains(kind) && version == BlockKinds.Version
                             && o.Count == BlockFields.Length && BlockFields.All(o.ContainsKey);
                var block = new NoteBlock(id, kind, version, (JsonObject)data.DeepClone(), refs);
                list.Add(plain ? block : block with { Raw = raw });
            }
            return Result<BlockDocument>.Success(new BlockDocument(list));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return Result<BlockDocument>.Fail(LeafErrors.JsonInvalid, "note");
        }
    }

    public static string Sha256(string json) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
}
