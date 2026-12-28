// From Leaf Stem v5.4.0 (3cade0c), S6.60.
namespace LeafStem.Core.Models;

/// <summary>
/// Quota tracking dimension for an agent or provider.
/// </summary>
public enum QuotaDimension
{
    RequestsPerMinute,
    TokensPerDay,
    DailyRunBudget,
    LocalContextUsage
}

/// <summary>
/// Configurable quota thresholds, cooldown duration, and fallback agent routing policy.
/// </summary>
public sealed record QuotaPolicy(
    string AgentId,
    QuotaDimension Dimension,
    long Limit,
    double WarningThresholdRatio = 0.80,
    double CriticalThresholdRatio = 0.95,
    int DefaultCooldownMinutes = 15,
    string FallbackAgentId = "local-qwen");

/// <summary>
/// Live quota usage and cooldown recovery snapshot for a single agent.
/// </summary>
public sealed record QuotaSnapshot(
    string AgentId,
    QuotaDimension Dimension,
    long Used,
    long Limit,
    bool IsCoolingDown,
    DateTimeOffset? CooldownEndsAtUtc,
    string? CooldownReason,
    DateTimeOffset UpdatedAtUtc)
{
    public double UsedRatio => Limit > 0 ? Math.Clamp((double)Used / Limit, 0.0, 1.0) : 0.0;
    public double RemainingRatio => IsCoolingDown ? 0.0 : Math.Clamp(1.0 - UsedRatio, 0.0, 1.0);

    public string RemainingCooldownText
    {
        get
        {
            if (!IsCoolingDown || CooldownEndsAtUtc is null)
            {
                return "可用";
            }

            var remaining = CooldownEndsAtUtc.Value - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                return "即將恢復";
            }

            return remaining.TotalHours >= 1
                ? $"冷卻中 {remaining:hh\\:mm\\:ss}"
                : $"冷卻中 {remaining:mm\\:ss}";
        }
    }

    public string EstimatedRecoveryLocalTimeText =>
        IsCoolingDown && CooldownEndsAtUtc is not null
            ? CooldownEndsAtUtc.Value.ToLocalTime().ToString("HH:mm:ss")
            : "—";
}

/// <summary>
/// Record of an automatic or manual relay handoff between two agents.
/// </summary>
public sealed record RelayHandoffRecord(
    string TaskId,
    string FromAgentId,
    string ToAgentId,
    string Reason,
    DateTimeOffset? EstimatedRecoveryUtc,
    int HopNumber,
    DateTimeOffset HandedOffAtUtc);
