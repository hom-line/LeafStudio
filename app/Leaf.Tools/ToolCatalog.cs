using System.Text.RegularExpressions;
using Leaf.Artifacts;
using Leaf.Contracts;

namespace Leaf.Tools;

/// <summary>P2 A: the tools the bus knows, registered in code only (never read from a file, a Skill, an MCP schema
/// or a document). One entry per tool id; once a bus is made from it the catalog is frozen and nothing can be added
/// or changed. A manifest that asks for something the bus never gives (network, shell, sending out) can be
/// registered, so that a call to it is refused and recorded (AGENT-01).</summary>
public sealed partial class ToolCatalog
{
    private readonly Dictionary<string, (ToolManifest Manifest, IToolAdapter Adapter)> _tools = new(StringComparer.Ordinal);

    [GeneratedRegex("^[a-z][a-z0-9_]{0,39}$")]
    private static partial Regex ParamName();

    public bool Frozen { get; private set; }

    public IReadOnlyList<ToolManifest> Manifests => [.. _tools.Values.Select(t => t.Manifest).OrderBy(m => m.ToolId, StringComparer.Ordinal)];

    /// <summary>The manifest back, or TOOL_INVALID naming the first bad part: frozen, duplicate, input, parameters,
    /// output, data_handling, summary.</summary>
    public Result<ToolManifest> Register(ToolManifest? manifest, IToolAdapter? adapter)
    {
        if (Frozen) return Result<ToolManifest>.Fail(LeafErrors.ToolInvalid, "frozen");
        if (manifest is null || adapter is null || manifest.Descriptor is null) return Result<ToolManifest>.Fail(LeafErrors.ToolInvalid, "manifest");
        var d = manifest.Descriptor;
        // The descriptor is made again through S6.1's checks, so a record built by hand cannot skip them.
        var again = ToolDescriptor.Create(d.ToolId, d.Version, d.Risk, d.Permissions, d.ResourceClass, d.Idempotency, d.TimeoutSeconds);
        if (!again.Ok) return Result<ToolManifest>.Fail(again.Failure!);
        if (Bad(manifest) is { } bad) return Result<ToolManifest>.Fail(LeafErrors.ToolInvalid, bad);
        if (_tools.ContainsKey(d.ToolId)) return Result<ToolManifest>.Fail(LeafErrors.ToolInvalid, "duplicate");
        var copy = manifest with
        {
            Descriptor = again.Value,
            Input = manifest.Input with
            {
                ArtifactMediaTypes = manifest.Input.ArtifactMediaTypes is null ? null : [.. manifest.Input.ArtifactMediaTypes],
                Parameters = [.. manifest.Input.Parameters.Select(p => p with { Values = p.Values is null ? null : [.. p.Values] })],
            },
            Output = manifest.Output with { MediaTypes = [.. manifest.Output.MediaTypes] },
        };
        _tools.Add(d.ToolId, (copy, adapter));
        return Result<ToolManifest>.Success(copy);
    }

    internal void Freeze() => Frozen = true;

    internal (ToolManifest Manifest, IToolAdapter Adapter)? Find(string? toolId) =>
        toolId is not null && _tools.TryGetValue(toolId, out var t) ? t : null;

    private static string? Bad(ToolManifest m)
    {
        var i = m.Input;
        if (i is null || i.Parameters is null || i.MinArtifacts < 0 || i.MaxArtifacts < i.MinArtifacts || i.MaxArtifacts > 100) return "input";
        if (i.ArtifactMediaTypes is { } types && (types.Count == 0 || types.Any(t => !Names.IsMediaType(t)))) return "input";
        if (i.Parameters.Count > 32 || i.Parameters.Select(p => p?.Name).Distinct().Count() != i.Parameters.Count) return "parameters";
        foreach (var p in i.Parameters)
        {
            if (p is null || p.Name is null || !ParamName().IsMatch(p.Name) || !Enum.IsDefined(p.Type)) return "parameters";
            if (LeafJson.SecretField(new System.Text.Json.Nodes.JsonObject { [p.Name] = 1 }, "") is not null) return "parameters";
            if (p.MaxLength is < 1 or > 4096 || p.Min > p.Max) return "parameters";
            if ((p.Type == ParamType.Enum) != (p.Values is { Count: > 0 })) return "parameters";
            if (p.Values is { } values && (values.Count > 64 || values.Any(v => string.IsNullOrEmpty(v) || v.Length > p.MaxLength) || values.Distinct().Count() != values.Count)) return "parameters";
        }
        var o = m.Output;
        if (o is null || o.MediaTypes is null || o.MaxOutputs is < 0 or > 32 || o.MaxBytes < 1 || o.MaxBytes > OutputSchema.Limit) return "output";
        if ((o.MaxOutputs == 0) != (o.MediaTypes.Count == 0) || o.MediaTypes.Any(t => !Names.IsMediaType(t))) return "output";
        bool writes = m.Descriptor.Permissions.Any(p => p is ToolPermission.Create or ToolPermission.WriteNew or ToolPermission.Modify or ToolPermission.Delete);
        if (o.MaxOutputs > 0 && !writes) return "output";   // storing an artifact is creating something
        if (m.Data is null || !m.Data.LocalOnly) return "data_handling";
        if (m.Data.Cacheable && (m.Descriptor.Idempotency != Idempotency.Safe || o.MaxOutputs != 1)) return "data_handling";
        if (string.IsNullOrWhiteSpace(m.Summary) || m.Summary.Length > 200) return "summary";
        return null;
    }
}
