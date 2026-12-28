// From Leaf Stem v5.4.0 (3cade0c), S6.60.
namespace LeafStem.Core.Models;

/// <summary>
/// Supported background agent task categories.
/// </summary>
public enum AgentTaskType
{
    BatchOcr,
    NoteSummary,
    DocumentTranslation,
    ExternalCli
}

/// <summary>
/// Lifecycle status of a background agent run.
/// </summary>
public enum AgentRunStatus
{
    Queued,
    Running,
    WaitingR2,
    WaitingR3,
    Completed,
    Failed,
    Cancelled
}

/// <summary>
/// Represents an isolated background agent task with its own temporary workspace
/// and read-only source file references.
/// </summary>
public sealed record AgentRunTask(
    string RunId,
    string Title,
    AgentTaskType TaskType,
    AgentRunStatus Status,
    double ProgressPercent,
    string IsolatedTempDir,
    IReadOnlyList<string> ReadOnlySourcePaths,
    string? PendingProposalId,
    string? ErrorMessage,
    DateTimeOffset CreatedAt);
