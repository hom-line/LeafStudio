// From Leaf Stem v5.4.0 (3cade0c), S6.60.
namespace LeafStem.Core.Models;

/// <summary>
/// Execution backend category for hot-swappable primary agent harnesses and Companion Mode.
/// </summary>
public enum AgentHarnessKind
{
    LeafLocal,
    ClaudeCodeCli,
    OpenAiCodexCli,
    GeminiCli,
    CompanionExternal
}

/// <summary>
/// Descriptor for a selectable agent execution harness in Leaf Stem's composer and Companion Mode.
/// </summary>
public sealed record AgentHarnessProfile(
    string Id,
    AgentHarnessKind Kind,
    string DisplayName,
    string ShortLabel,
    string? CliCommand,
    bool IsOfflineByDefault,
    bool IsInstalled,
    string? ResolvedExecutablePath,
    string PermissionBadgeText,
    string Description);
