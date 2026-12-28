namespace Leaf.Contracts;

/// <summary>V5.5 section 8.2 step 3: what a tool may do. A tool record asks for these; it never grants them itself
/// (the permission broker of a later stage decides). EXTERNAL_SEND is only a word here: Leaf has no such tool and no
/// network feature may be added (CLAUDE.md rule 1.5, S6.0 W4 A).</summary>
public enum ToolPermission { Read, Create, WriteNew, Modify, Delete, Shell, ExternalSend }

public enum RiskTier { Low, Medium, High }

/// <summary>V5.5 section 5.3: can the same call be run again? Safe (pure work), CheckFirst (look at the result before
/// repeating), NeverRetry (an outside side effect: a person decides).</summary>
public enum Idempotency { Safe, CheckFirst, NeverRetry }

/// <summary>S6.1 X7 A: the record a tool registers with (V5.5 section 8: id, version, riskTier, resourceClass,
/// idempotencyPolicy, timeout, permissions). Only the format: no tool is registered anywhere yet.</summary>
public sealed record ToolDescriptor(string ToolId, string Version, RiskTier Risk, IReadOnlyList<ToolPermission> Permissions,
    string ResourceClass, Idempotency Idempotency, int TimeoutSeconds)
{
    public const int MaxTimeoutSeconds = 24 * 60 * 60;
    public static readonly IReadOnlyList<string> ResourceClasses = ["cpu", "gpu", "io", "network"];

    /// <summary>The record, or TOOL_INVALID naming the first bad field.</summary>
    public static Result<ToolDescriptor> Create(string? toolId, string? version, RiskTier risk,
        IReadOnlyList<ToolPermission>? permissions, string? resourceClass, Idempotency idempotency, int timeoutSeconds)
    {
        string? bad =
            !ActorContext.IsActorId(toolId) ? "tool_id" :
            !Versions.IsVersion(version) ? "version" :
            !Enum.IsDefined(risk) ? "risk_tier" :
            permissions is null || permissions.Count == 0 || permissions.Distinct().Count() != permissions.Count
                || permissions.Any(p => !Enum.IsDefined(p)) ? "permissions" :
            resourceClass is null || !ResourceClasses.Contains(resourceClass) ? "resource_class" :
            !Enum.IsDefined(idempotency) ? "idempotency" :
            timeoutSeconds < 1 || timeoutSeconds > MaxTimeoutSeconds ? "timeout_seconds" : null;
        // A tool that deletes, runs a shell or sends something out is never low risk, and never retried blindly.
        if (bad is null && permissions!.Any(p => p is ToolPermission.Delete or ToolPermission.Shell or ToolPermission.ExternalSend))
            bad = risk != RiskTier.High ? "risk_tier" : idempotency == Idempotency.Safe ? "idempotency" : null;
        return bad is null
            ? Result<ToolDescriptor>.Success(new ToolDescriptor(toolId!, version!, risk, [.. permissions!], resourceClass!, idempotency, timeoutSeconds))
            : Result<ToolDescriptor>.Fail(LeafErrors.ToolInvalid, bad);
    }
}

/// <summary>Version text: 1 to 4 dot-separated numbers ("0.9.2", "158.0.8125"), at most 32 characters.</summary>
public static class Versions
{
    public static bool IsVersion(string? v)
    {
        if (string.IsNullOrEmpty(v) || v.Length > 32) return false;
        string[] parts = v.Split('.');
        return parts.Length <= 4 && parts.All(p => p.Length is > 0 and <= 9 && p.All(char.IsAsciiDigit));
    }
}
