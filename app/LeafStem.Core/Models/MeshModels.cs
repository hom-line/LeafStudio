// From Leaf Stem v5.4.0 (3cade0c), S6.60.
namespace LeafStem.Core.Models;

/// <summary>
/// Identity and brand color tokens for a local Leaf Stem agent participant.
/// </summary>
public sealed record AgentIdentity(
    string Id,
    string DisplayName,
    string Role,
    string AccentHexLight,
    string AccentHexDark,
    string MentionHandle)
{
    public static readonly AgentIdentity LocalQwen = new(
        Id: "local-qwen",
        DisplayName: "Qwen2.5 本機主力",
        Role: "Primary Local Writer & Reasoner",
        AccentHexLight: "#639922",
        AccentHexDark: "#9FE1CB",
        MentionHandle: "@qwen");

    public static readonly AgentIdentity CliWorker = new(
        Id: "cli-worker",
        DisplayName: "本機 CLI 代理",
        Role: "Isolated Local CLI Executor",
        AccentHexLight: "#0284C7",
        AccentHexDark: "#38BDF8",
        MentionHandle: "@cli");

    public static readonly AgentIdentity StandbyAgent = new(
        Id: "standby-agent",
        DisplayName: "備援分析代理",
        Role: "Standby Analysis Assistant",
        AccentHexLight: "#D97706",
        AccentHexDark: "#FBBF24",
        MentionHandle: "@standby");

    public static readonly AgentIdentity PeerReviewer = new(
        Id: "peer-reviewer",
        DisplayName: "審查代理",
        Role: "Diff & Quality Reviewer",
        AccentHexLight: "#7C3AED",
        AccentHexDark: "#C4B5FD",
        MentionHandle: "@review");

    public static IReadOnlyList<AgentIdentity> DefaultRoster { get; } =
    [
        LocalQwen,
        CliWorker,
        StandbyAgent,
        PeerReviewer
    ];

    public static AgentIdentity ResolveByIdOrDefault(string? agentId) =>
        DefaultRoster.FirstOrDefault(a => string.Equals(a.Id, agentId, StringComparison.OrdinalIgnoreCase))
        ?? LocalQwen;

    public static AgentIdentity? FindByMention(string? mentionHandle) =>
        DefaultRoster.FirstOrDefault(a => string.Equals(a.MentionHandle, mentionHandle, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Live visual state of a vein stream rail.
/// </summary>
public enum VeinStreamStatus
{
    Idle,
    Thinking,
    Streaming,
    CoolingDown,
    HandingOff,
    WaitingReview,
    Completed,
    Failed
}

/// <summary>
/// A colored segment along a vein rail representing one agent's contribution or handoff.
/// </summary>
public sealed record VeinRelaySegment(
    string AgentId,
    string AccentHex,
    double StartRatio,
    double EndRatio,
    string? HandoffNote = null);

/// <summary>
/// Full state snapshot for a single task's vein stream rail and expandable detail drawer.
/// </summary>
public sealed record VeinStreamState(
    string TaskId,
    string CurrentAgentId,
    VeinStreamStatus Status,
    string CompactMessage,
    double TokensPerSecond,
    double ProgressRatio,
    IReadOnlyList<VeinRelaySegment> RelaySegments,
    string DetailLog,
    string PromptSnapshot,
    string IsolatedDir);

/// <summary>
/// Per-file line change statistics displayed inside an inline Diff summary card.
/// </summary>
public sealed record FileDiffStat(
    string FileName,
    string RelativePath,
    int AddedLines,
    int RemovedLines);

/// <summary>
/// Compact inline Diff summary attachment persisted in session JSONL ("N files changed +X -Y [Review]").
/// </summary>
public sealed record DiffSummaryAttachment(
    string ProposalId,
    IReadOnlyList<FileDiffStat> Files,
    int TotalAdded,
    int TotalRemoved);

/// <summary>
/// Execution status for an individual step in the live agent plan card.
/// </summary>
public enum AgentPlanStepStatus
{
    Pending,
    Running,
    Completed,
    Failed
}

/// <summary>
/// Single step item inside the Antigravity-style live agent task plan card.
/// </summary>
public sealed record AgentPlanStep(
    string Id,
    string Title,
    AgentPlanStepStatus Status,
    string Detail = "");

/// <summary>
/// Persisted &amp; live execution state for an agent's plan checklist and collapsible thinking drawer.
/// </summary>
public sealed record AgentThinkingState(
    IReadOnlyList<AgentPlanStep> PlanSteps,
    string CurrentActivityText,
    DateTimeOffset StartedAtUtc,
    double ElapsedSeconds,
    IReadOnlyList<string> ThinkingChunks,
    bool IsCompleted,
    bool IsExpanded = false);

/// <summary>
/// A single message persisted in session JSONL for project squad live memory.
/// </summary>
public sealed record SquadChatMessage(
    string MessageId,
    DateTimeOffset TimestampUtc,
    string SenderType,
    string? AgentId,
    string SenderName,
    string AccentHex,
    string Content,
    IReadOnlyList<string> MentionedHandles,
    string? LinkedTaskId = null,
    string? LinkedProposalId = null,
    IReadOnlyList<string>? StepTraces = null,
    DiffSummaryAttachment? DiffSummary = null,
    AgentThinkingState? ThinkingState = null);

/// <summary>
/// Execution status of a conversation session in the workspace conversation list.
/// </summary>
public enum ConversationSessionStatus
{
    Idle,
    Running,
    WaitingReview,
    NeedsInput
}

/// <summary>
/// Metadata for a single multi-conversation session stored in sessions/sessions.json.
/// </summary>
public sealed record ConversationSession(
    string SessionId,
    string Title,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    ConversationSessionStatus Status,
    int MessageCount,
    string PreviewText);

/// <summary>
/// Structured handoff baton persisted as human-readable BATON.md.
/// </summary>
public sealed record RelayBaton(
    string Objective,
    IReadOnlyList<string> AgreedDecisions,
    IReadOnlyList<string> PendingSteps,
    IReadOnlyList<string> ActiveArtifacts,
    string LastUpdatedByAgentId,
    DateTimeOffset UpdatedAtUtc);

/// <summary>
/// Trigger condition for a local workspace automation rule.
/// </summary>
public enum AutomationTriggerType
{
    OnDiffCreated,
    OnMessageInterval,
    ManualMacro
}

/// <summary>
/// Local read-only or review-gated action executed by an automation rule.
/// </summary>
public enum AutomationActionType
{
    AutoPeerReview,
    AutoDistillBaton,
    RunReadOnlyCheck
}

/// <summary>
/// Persisted local automation rule stored in workspaces/&lt;workspaceId&gt;/automations.json.
/// </summary>
public sealed record AutomationRule(
    string Id,
    string Name,
    string Description,
    AutomationTriggerType TriggerType,
    AutomationActionType ActionType,
    bool IsEnabled,
    DateTimeOffset? LastTriggeredAtUtc,
    int RunCount);

/// <summary>
/// Severity level for an AI peer-review sticky note on a Diff hunk.
/// </summary>
public enum PeerReviewSeverity
{
    Info,
    Warning
}

/// <summary>
/// Read-only risk/quality sticky note generated by peer-reviewer (@review) for a Diff hunk.
/// </summary>
public sealed record PeerReviewNote(
    string NoteId,
    string ReviewerAgentId,
    string AccentHex,
    int HunkIndex,
    PeerReviewSeverity Severity,
    string Comment,
    DateTimeOffset CreatedAtUtc);
