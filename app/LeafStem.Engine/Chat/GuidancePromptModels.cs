// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LeafStem.Engine.Chat;

/// <summary>
/// Risk classification for interactive guidance & authorization cards.
/// </summary>
public enum GuidanceRiskLevel
{
    /// <summary>🟢 唯讀安全 — strictly read-only inspection or clarification.</summary>
    ReadOnlySafe,

    /// <summary>🟡 隔離執行 — build, test, or isolated sandbox execution.</summary>
    IsolatedExecution,

    /// <summary>🔴 變更授權 — file write, deletion, or system-modifying operation.</summary>
    WriteAuthorization
}

/// <summary>
/// Distinguishes command/tool approval prompts from AI clarification wizard prompts.
/// </summary>
public enum GuidancePromptKind
{
    CommandApproval,
    ClarificationWizard
}

/// <summary>
/// Permission scope or action semantic associated with a guidance option.
/// </summary>
public enum GuidanceOptionScope
{
    Once,
    SessionAlways,
    WorkspaceAlways,
    SandboxDryRun,
    CustomInput,
    Reject
}

/// <summary>
/// A single numbered choice displayed inside <c>LeafGuidanceCardControl</c>.
/// </summary>
public sealed record GuidanceOption(
    int Index,
    string Id,
    string Title,
    string Description,
    GuidanceOptionScope Scope,
    bool IsDestructive = false);

/// <summary>
/// Input specification for an interactive keyboard-driven guidance or authorization card.
/// </summary>
public sealed record GuidancePromptRequest(
    string RequestId,
    string Title,
    GuidanceRiskLevel RiskLevel,
    GuidancePromptKind Kind,
    string? PreviewCode,
    string? PreviewLanguage,
    bool AllowInlineEdit,
    bool AllowMultiSelect,
    IReadOnlyList<GuidanceOption> Options,
    string? PermissionKey = null);

/// <summary>
/// Structured user decision returned when a guidance card is confirmed or skipped.
/// </summary>
public sealed record GuidancePromptDecision(
    string RequestId,
    bool Accepted,
    bool Skipped,
    IReadOnlyList<string> SelectedOptionIds,
    string? EditedCommandText = null,
    string? CustomReplyText = null);

/// <summary>
/// Lightweight parser that extracts structured <c>```leaf-guidance { ... } ```</c> blocks
/// from local AI replies into a <see cref="GuidancePromptRequest"/>, safely degrading to null on invalid JSON.
/// </summary>
public static class GuidancePromptParser
{
    private static readonly Regex GuidanceFenceRegex = new(
        @"```leaf-guidance\s*\r?\n(?<json>[\s\S]*?)```",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private sealed class RawGuidanceDto
    {
        public string? Title { get; set; }
        public string? RiskLevel { get; set; }
        public string? Kind { get; set; }
        public string? PreviewCode { get; set; }
        public string? PreviewLanguage { get; set; }
        public bool AllowInlineEdit { get; set; }
        public bool AllowMultiSelect { get; set; }
        public List<RawGuidanceOptionDto>? Options { get; set; }
    }

    private sealed class RawGuidanceOptionDto
    {
        public string? Id { get; set; }
        public string? Title { get; set; }
        public string? Description { get; set; }
        public string? Scope { get; set; }
        public bool IsDestructive { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    /// <summary>
    /// Attempts to parse the first <c>```leaf-guidance</c> JSON block in an AI reply.
    /// Returns false without throwing if no block exists or if the JSON is malformed.
    /// </summary>
    public static bool TryParseFromAssistantReply(string? assistantMarkdown, out GuidancePromptRequest? request)
    {
        request = null;
        if (string.IsNullOrWhiteSpace(assistantMarkdown))
        {
            return false;
        }

        var match = GuidanceFenceRegex.Match(assistantMarkdown);
        if (!match.Success)
        {
            return false;
        }

        string json = match.Groups["json"].Value.Trim();
        if (string.IsNullOrEmpty(json))
        {
            return false;
        }

        try
        {
            var dto = JsonSerializer.Deserialize<RawGuidanceDto>(json, JsonOptions);
            if (dto is null || string.IsNullOrWhiteSpace(dto.Title) || dto.Options is null || dto.Options.Count == 0)
            {
                return false;
            }

            var options = new List<GuidanceOption>(dto.Options.Count);
            int idx = 1;
            foreach (var raw in dto.Options)
            {
                if (raw is null || string.IsNullOrWhiteSpace(raw.Title))
                {
                    continue;
                }

                string id = string.IsNullOrWhiteSpace(raw.Id) ? $"opt-{idx}" : raw.Id.Trim();
                var scope = ParseScope(raw.Scope);
                options.Add(new GuidanceOption(
                    Index: idx,
                    Id: id,
                    Title: raw.Title.Trim(),
                    Description: raw.Description?.Trim() ?? string.Empty,
                    Scope: scope,
                    IsDestructive: raw.IsDestructive));
                idx++;
            }

            if (options.Count == 0)
            {
                return false;
            }

            request = new GuidancePromptRequest(
                RequestId: "guide-" + Guid.NewGuid().ToString("N")[..10],
                Title: dto.Title.Trim(),
                RiskLevel: ParseRiskLevel(dto.RiskLevel),
                Kind: ParseKind(dto.Kind),
                PreviewCode: string.IsNullOrWhiteSpace(dto.PreviewCode) ? null : dto.PreviewCode,
                PreviewLanguage: string.IsNullOrWhiteSpace(dto.PreviewLanguage) ? null : dto.PreviewLanguage.Trim(),
                AllowInlineEdit: dto.AllowInlineEdit,
                AllowMultiSelect: dto.AllowMultiSelect,
                Options: options);
            return true;
        }
        catch
        {
            request = null;
            return false;
        }
    }

    private static GuidanceRiskLevel ParseRiskLevel(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return GuidanceRiskLevel.ReadOnlySafe;
        return value.Trim().ToLowerInvariant() switch
        {
            "isolatedexecution" or "isolated" or "sandbox" or "yellow" => GuidanceRiskLevel.IsolatedExecution,
            "writeauthorization" or "write" or "destructive" or "red" => GuidanceRiskLevel.WriteAuthorization,
            _ => GuidanceRiskLevel.ReadOnlySafe
        };
    }

    private static GuidancePromptKind ParseKind(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return GuidancePromptKind.ClarificationWizard;
        return value.Trim().ToLowerInvariant() switch
        {
            "commandapproval" or "command" or "approval" => GuidancePromptKind.CommandApproval,
            _ => GuidancePromptKind.ClarificationWizard
        };
    }

    private static GuidanceOptionScope ParseScope(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return GuidanceOptionScope.Once;
        return value.Trim().ToLowerInvariant() switch
        {
            "sessionalways" or "session" => GuidanceOptionScope.SessionAlways,
            "workspacealways" or "workspace" => GuidanceOptionScope.WorkspaceAlways,
            "sandboxdryrun" or "sandbox" => GuidanceOptionScope.SandboxDryRun,
            "custominput" or "custom" => GuidanceOptionScope.CustomInput,
            "reject" or "deny" or "cancel" => GuidanceOptionScope.Reject,
            _ => GuidanceOptionScope.Once
        };
    }
}
