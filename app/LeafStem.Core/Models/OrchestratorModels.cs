// From Leaf Stem v5.4.0 (3cade0c), S6.60.
namespace LeafStem.Core.Models;

/// <summary>
/// Transparent project memory state for SOUL.md and MEMORY.md in the active workspace.
/// </summary>
public sealed record ProjectMemoryState(
    string WorkspaceRoot,
    string SoulFilePath,
    string MemoryFilePath,
    bool IsSoulActive,
    bool IsMemoryActive,
    DateTimeOffset LastSyncedAt);

/// <summary>
/// Type of change represented by a diff hunk.
/// </summary>
public enum DiffChangeType
{
    Unchanged,
    Added,
    Removed,
    Modified
}

/// <summary>
/// A contiguous block of changed or unchanged lines between Original and Proposed text.
/// </summary>
public sealed record DiffHunk(
    int OldStartLine,
    int NewStartLine,
    IReadOnlyList<string> OriginalLines,
    IReadOnlyList<string> ProposedLines,
    DiffChangeType ChangeType);

/// <summary>
/// User-authored review annotation attached to a specific diff hunk.
/// </summary>
public sealed record BlockAnnotation(
    int HunkIndex,
    string Comment,
    DateTimeOffset CreatedAt);

/// <summary>
/// Risk classification for proposals entering the "Wait for You to Decide" review queue.
/// </summary>
public enum ReviewRiskLevel
{
    R2,
    R3
}

/// <summary>
/// Pending AI edit proposal awaiting user review, annotation, targeted revision, or Save-As approval.
/// </summary>
public sealed record DiffProposal(
    string ProposalId,
    string SourceFilePath,
    string TargetSavePath,
    string OriginalText,
    string ProposedText,
    IReadOnlyList<DiffHunk> Hunks,
    IReadOnlyList<BlockAnnotation> Annotations,
    ReviewRiskLevel RiskLevel);

/// <summary>
/// Atomic multi-file proposal grouping multiple <see cref="DiffProposal"/> items
/// into a single versioned output batch folder without ever modifying original sources.
/// </summary>
public sealed record MultiFileDiffProposal(
    string BatchId,
    string Title,
    string Description,
    IReadOnlyList<DiffProposal> FileProposals,
    string OutputBatchFolderPath,
    DateTimeOffset CreatedAtUtc);
