// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Text.RegularExpressions;

namespace LeafStem.Engine.Chat;

/// <summary>
/// Parsed breadcrumb display components for the conversation header:
/// workspace folder name (or "無專案模式"), full workspace path for tooltip, and normalized conversation title.
/// </summary>
public sealed record ConversationBreadcrumbParts(
    string WorkspaceName,
    string WorkspaceFullPath,
    string ConversationTitle,
    bool HasWorkspace);

/// <summary>
/// Represents a single user-prompt turn node in the vertical conversation node rail.
/// </summary>
public sealed record ConversationTurnNode(
    int TurnIndex,
    int TotalTurns,
    string MessageId,
    string PreviewText,
    string TimestampText,
    bool IsActive);

/// <summary>
/// Visibility flags for the smart up/down navigation arrows integrated at the top/bottom of the node rail.
/// </summary>
public sealed record ScrollArrowVisibility(
    bool ShowUp,
    bool ShowDown);

/// <summary>
/// Pure, deterministic C# logic for the v5.3.2 conversation header breadcrumb,
/// turn node rail windowing, smart scroll arrow visibility, and target turn navigation.
/// </summary>
public static class ConversationNavigatorLogic
{
    public const string NoProjectWorkspaceLabel = "無專案模式";
    public const string DefaultConversationTitle = "新對話";
    public const int MaxVisibleRailNodes = 15;
    public const int SlidingWindowThreshold = 16;

    private static readonly Regex MultiWhitespaceRegex = new(@"\s+", RegexOptions.Compiled);

    /// <summary>
    /// Extracts the leaf folder name from a workspace path (falling back to "無專案模式")
    /// and normalizes the conversation title (falling back to "新對話").
    /// </summary>
    public static ConversationBreadcrumbParts FormatBreadcrumb(string? workspacePath, string? conversationTitle)
    {
        string workspaceName = NoProjectWorkspaceLabel;
        string fullPath = string.Empty;
        bool hasWorkspace = false;

        if (!string.IsNullOrWhiteSpace(workspacePath))
        {
            string trimmedPath = workspacePath.Trim();
            string withoutTrailingSeparators = trimmedPath.TrimEnd('\\', '/');

            if (!string.IsNullOrEmpty(withoutTrailingSeparators))
            {
                fullPath = trimmedPath;
                int lastSep = withoutTrailingSeparators.LastIndexOfAny(['\\', '/']);
                string candidate = lastSep >= 0
                    ? withoutTrailingSeparators[(lastSep + 1)..]
                    : withoutTrailingSeparators;

                if (!string.IsNullOrWhiteSpace(candidate))
                {
                    workspaceName = candidate;
                    hasWorkspace = true;
                }
            }
            else if (trimmedPath.Length > 0)
            {
                // Root-only path such as "\" or "/"
                fullPath = trimmedPath;
                workspaceName = trimmedPath;
                hasWorkspace = true;
            }
        }

        string normalizedTitle = NormalizeTitle(conversationTitle);
        return new ConversationBreadcrumbParts(
            WorkspaceName: workspaceName,
            WorkspaceFullPath: fullPath,
            ConversationTitle: normalizedTitle,
            HasWorkspace: hasWorkspace);
    }

    /// <summary>
    /// Normalizes a conversation title by collapsing line breaks and repeated whitespace,
    /// falling back to "新對話" when empty.
    /// </summary>
    public static string NormalizeTitle(string? rawTitle)
    {
        if (string.IsNullOrWhiteSpace(rawTitle))
        {
            return DefaultConversationTitle;
        }

        string normalized = MultiWhitespaceRegex.Replace(rawTitle.Trim(), " ");
        return string.IsNullOrWhiteSpace(normalized) ? DefaultConversationTitle : normalized;
    }

    /// <summary>
    /// Formats a concise 2-line preview snippet from a user turn's raw message text.
    /// </summary>
    public static string FormatTurnPreview(string? rawContent, int maxChars = 72)
    {
        if (string.IsNullOrWhiteSpace(rawContent))
        {
            return "（空白提問）";
        }

        string collapsed = MultiWhitespaceRegex.Replace(rawContent.Trim(), " ");
        if (collapsed.Length <= maxChars)
        {
            return collapsed;
        }

        return collapsed[..Math.Max(1, maxChars - 1)].TrimEnd() + "…";
    }

    /// <summary>
    /// Formats a local-time short timestamp such as "上午 11:02" or "下午 03:45".
    /// </summary>
    public static string FormatTurnTimestamp(DateTimeOffset timestampUtc)
    {
        var local = timestampUtc.ToLocalTime();
        string period = local.Hour < 12 ? "上午" : "下午";
        int hour12 = local.Hour % 12;
        if (hour12 == 0)
        {
            hour12 = 12;
        }

        return $"{period} {hour12:00}:{local.Minute:00}";
    }

    /// <summary>
    /// Computes which smart scroll arrows (Up / Down) should be shown based on scroll geometry
    /// and pointer/wheel activity.
    /// </summary>
    public static ScrollArrowVisibility ComputeScrollArrows(
        double extentHeight,
        double viewportHeight,
        double offsetY,
        bool isPointerOverRail,
        bool isWheelRecentlyActive,
        double edgeTolerance = 4.0)
    {
        if (extentHeight <= viewportHeight + edgeTolerance)
        {
            return new ScrollArrowVisibility(ShowUp: false, ShowDown: false);
        }

        if (!isPointerOverRail && !isWheelRecentlyActive)
        {
            return new ScrollArrowVisibility(ShowUp: false, ShowDown: false);
        }

        double maxOffset = Math.Max(0.0, extentHeight - viewportHeight);
        bool atTop = offsetY <= edgeTolerance;
        bool atBottom = offsetY >= maxOffset - edgeTolerance;

        if (atTop && atBottom)
        {
            return new ScrollArrowVisibility(ShowUp: false, ShowDown: false);
        }

        if (atTop)
        {
            return new ScrollArrowVisibility(ShowUp: false, ShowDown: true);
        }

        if (atBottom)
        {
            return new ScrollArrowVisibility(ShowUp: true, ShowDown: false);
        }

        return new ScrollArrowVisibility(ShowUp: true, ShowDown: true);
    }

    /// <summary>
    /// Computes the next 1-based target turn index when clicking the Up or Down arrow.
    /// Returns 0 when there are no turns.
    /// </summary>
    public static int ComputeNextTargetTurn(int currentTurnIndex, int totalTurns, bool moveUp, bool jumpToExtreme)
    {
        if (totalTurns <= 0)
        {
            return 0;
        }

        if (jumpToExtreme)
        {
            return moveUp ? 1 : totalTurns;
        }

        int clampedCurrent = Math.Clamp(currentTurnIndex, 1, totalTurns);
        if (moveUp)
        {
            return Math.Max(1, clampedCurrent - 1);
        }

        return Math.Min(totalTurns, clampedCurrent + 1);
    }

    /// <summary>
    /// Applies a sliding window centered on the active turn when total turns exceed 16,
    /// returning at most 15 nodes so the vertical rail never overflows its container.
    /// </summary>
    public static IReadOnlyList<ConversationTurnNode> SelectVisibleNodes(IReadOnlyList<ConversationTurnNode> allNodes)
    {
        if (allNodes.Count <= SlidingWindowThreshold)
        {
            return allNodes;
        }

        int activeIdx = -1;
        for (int i = 0; i < allNodes.Count; i++)
        {
            if (allNodes[i].IsActive)
            {
                activeIdx = i;
                break;
            }
        }

        if (activeIdx < 0)
        {
            activeIdx = allNodes.Count - 1;
        }

        int half = MaxVisibleRailNodes / 2;
        int start = activeIdx - half;
        if (start < 0)
        {
            start = 0;
        }

        if (start + MaxVisibleRailNodes > allNodes.Count)
        {
            start = Math.Max(0, allNodes.Count - MaxVisibleRailNodes);
        }

        var result = new List<ConversationTurnNode>(MaxVisibleRailNodes);
        for (int i = start; i < start + MaxVisibleRailNodes && i < allNodes.Count; i++)
        {
            result.Add(allNodes[i]);
        }

        return result;
    }
}
