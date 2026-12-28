using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Leaf.Contracts;

namespace Leaf.Search;

/// <summary>S6.6 G8 A (V5.5 section 7.1, ADR-0019): the cache key is the SHA-256 of a fixed-form JSON of every part
/// that changes the result: source bytes and version, tool and version, model and version, parameters, prompt hash,
/// review revision and policy scope. The same parts always give the same key; parameter key order and spaces do not
/// matter; any change in a part gives another key. Pure.</summary>
public static partial class CacheKey
{
    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Hex64();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._:/+-]{0,127}$")]
    private static partial Regex Name();

    /// <summary>The key (64 lower-case hex characters), or CACHE_KEY_INCOMPLETE naming the part that is missing or
    /// wrong.</summary>
    public static Result<string> Compute(CacheKeyParts? parts)
    {
        Result<string> Bad(string part) => Result<string>.Fail(LeafErrors.CacheKeyIncomplete, part);
        if (parts is null) return Bad("parts");
        if (parts.SourceSha256 is null || !Hex64().IsMatch(parts.SourceSha256)) return Bad("source_sha256");
        if (string.IsNullOrWhiteSpace(parts.SourceRevision) || parts.SourceRevision.Length > 64) return Bad("source_revision");
        if (parts.ToolId is null || !Name().IsMatch(parts.ToolId)) return Bad("tool_id");
        if (parts.ToolVersion is null || !Name().IsMatch(parts.ToolVersion)) return Bad("tool_version");
        if (string.IsNullOrWhiteSpace(parts.PolicyScope) || parts.PolicyScope.Length > 512) return Bad("policy_scope");
        if ((parts.ModelId is null) != (parts.ModelVersion is null)) return Bad("model");
        if (parts.ModelId is not null && (!Name().IsMatch(parts.ModelId) || !Name().IsMatch(parts.ModelVersion!))) return Bad("model");
        if (parts.PromptSha256 is not null && !Hex64().IsMatch(parts.PromptSha256)) return Bad("prompt_sha256");
        if (parts.ReviewRevision is < 0) return Bad("review_revision");
        JsonNode parameters;
        try
        {
            parameters = JsonNode.Parse(parts.ParametersJson ?? "{}", documentOptions: new JsonDocumentOptions { MaxDepth = 16 }) as JsonObject
                         ?? throw new JsonException();
        }
        catch (JsonException) { return Bad("parameters"); }
        if (LeafJson.SecretField(parameters, "") is not null) return Bad("parameters_secret_field");
        var o = new JsonObject
        {
            ["v"] = 1,
            ["source_sha256"] = parts.SourceSha256,
            ["source_revision"] = parts.SourceRevision,
            ["tool_id"] = parts.ToolId,
            ["tool_version"] = parts.ToolVersion,
            ["model_id"] = parts.ModelId,
            ["model_version"] = parts.ModelVersion,
            ["parameters"] = Canonical(parameters),
            ["prompt_sha256"] = parts.PromptSha256,
            ["review_revision"] = parts.ReviewRevision,
            ["policy_scope"] = parts.PolicyScope,
        };
        return Result<string>.Success(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(o.ToJsonString()))));
    }

    /// <summary>The same JSON with every object's keys in ordinal order (arrays keep their order).</summary>
    internal static JsonNode? Canonical(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => new KeyValuePair<string, JsonNode?>(p.Key, Canonical(p.Value)))),
        JsonArray a => new JsonArray([.. a.Select(Canonical)]),
        null => null,
        _ => node.DeepClone(),
    };
}
