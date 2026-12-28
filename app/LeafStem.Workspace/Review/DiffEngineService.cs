// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using LeafStem.Core.Models;

namespace LeafStem.Orchestrator.Review;

/// <summary>
/// Computes line- and block-level diffs between Original and Proposed text,
/// producing structured <see cref="DiffHunk"/> entries for side-by-side review.
/// </summary>
public sealed class DiffEngineService
{
    public IReadOnlyList<DiffHunk> ComputeDiff(string originalText, string proposedText)
    {
        string[] oldLines = SplitLines(originalText);
        string[] newLines = SplitLines(proposedText);

        var ops = ComputeLcsOps(oldLines, newLines);
        var hunks = new List<DiffHunk>();

        int i = 0;
        while (i < ops.Count)
        {
            if (ops[i].Kind == OpKind.Equal)
            {
                int oldStart = ops[i].OldIndex + 1;
                int newStart = ops[i].NewIndex + 1;
                var lines = new List<string>();

                while (i < ops.Count && ops[i].Kind == OpKind.Equal)
                {
                    lines.Add(oldLines[ops[i].OldIndex]);
                    i++;
                }

                hunks.Add(new DiffHunk(
                    OldStartLine: oldStart,
                    NewStartLine: newStart,
                    OriginalLines: lines,
                    ProposedLines: lines,
                    ChangeType: DiffChangeType.Unchanged));
            }
            else
            {
                int oldStart = -1;
                int newStart = -1;
                var removed = new List<string>();
                var added = new List<string>();

                while (i < ops.Count && ops[i].Kind != OpKind.Equal)
                {
                    if (ops[i].Kind == OpKind.Delete)
                    {
                        if (oldStart < 0) oldStart = ops[i].OldIndex + 1;
                        removed.Add(oldLines[ops[i].OldIndex]);
                    }
                    else if (ops[i].Kind == OpKind.Insert)
                    {
                        if (newStart < 0) newStart = ops[i].NewIndex + 1;
                        added.Add(newLines[ops[i].NewIndex]);
                    }

                    i++;
                }

                if (oldStart < 0) oldStart = i < ops.Count ? ops[i].OldIndex + 1 : oldLines.Length + 1;
                if (newStart < 0) newStart = i < ops.Count ? ops[i].NewIndex + 1 : newLines.Length + 1;

                DiffChangeType changeType = (removed.Count > 0, added.Count > 0) switch
                {
                    (true, true) => DiffChangeType.Modified,
                    (false, true) => DiffChangeType.Added,
                    (true, false) => DiffChangeType.Removed,
                    _ => DiffChangeType.Unchanged
                };

                hunks.Add(new DiffHunk(
                    OldStartLine: oldStart,
                    NewStartLine: newStart,
                    OriginalLines: removed,
                    ProposedLines: added,
                    ChangeType: changeType));
            }
        }

        return hunks;
    }

    /// <summary>
    /// Composes final text by applying ProposedLines for selected hunks and preserving OriginalLines
    /// for unselected hunks, maintaining exact line ordering and newline structure.
    /// </summary>
    public string ComposeSelectedContent(
        IReadOnlyList<DiffHunk> hunks,
        IReadOnlyList<bool> selectedFlags,
        string lineEnding = "\n")
    {
        ArgumentNullException.ThrowIfNull(hunks);
        ArgumentNullException.ThrowIfNull(selectedFlags);

        var outputLines = new List<string>();
        for (int i = 0; i < hunks.Count; i++)
        {
            var hunk = hunks[i];
            if (hunk.ChangeType == DiffChangeType.Unchanged)
            {
                outputLines.AddRange(hunk.OriginalLines);
                continue;
            }

            bool isSelected = i < selectedFlags.Count && selectedFlags[i];
            var linesToUse = isSelected ? hunk.ProposedLines : hunk.OriginalLines;
            outputLines.AddRange(linesToUse);
        }

        return string.Join(lineEnding, outputLines);
    }

    /// <summary>
    /// Computes total added and removed line counts across all changed hunks.
    /// </summary>
    public static (int AddedLines, int RemovedLines) ComputeLineStats(IReadOnlyList<DiffHunk> hunks)
    {
        ArgumentNullException.ThrowIfNull(hunks);
        int added = 0;
        int removed = 0;

        foreach (var hunk in hunks)
        {
            if (hunk.ChangeType == DiffChangeType.Unchanged)
            {
                continue;
            }

            added += hunk.ProposedLines.Count;
            removed += hunk.OriginalLines.Count;
        }

        return (added, removed);
    }

    public DiffSummaryAttachment BuildSummaryAttachment(DiffProposal proposal, string? workspaceRoot = null)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        var hunks = proposal.Hunks.Count > 0 ? proposal.Hunks : ComputeDiff(proposal.OriginalText, proposal.ProposedText);
        var (added, removed) = ComputeLineStats(hunks);
        string fileName = Path.GetFileName(proposal.SourceFilePath);
        string relativePath = ResolveRelativeDisplayPath(proposal.SourceFilePath, workspaceRoot);

        return new DiffSummaryAttachment(
            ProposalId: proposal.ProposalId,
            Files: [new FileDiffStat(fileName, relativePath, added, removed)],
            TotalAdded: added,
            TotalRemoved: removed);
    }

    public DiffSummaryAttachment BuildSummaryAttachment(MultiFileDiffProposal batch, string? workspaceRoot = null)
    {
        ArgumentNullException.ThrowIfNull(batch);
        var files = new List<FileDiffStat>();
        int totalAdded = 0;
        int totalRemoved = 0;

        foreach (var fp in batch.FileProposals)
        {
            var hunks = fp.Hunks.Count > 0 ? fp.Hunks : ComputeDiff(fp.OriginalText, fp.ProposedText);
            var (added, removed) = ComputeLineStats(hunks);
            totalAdded += added;
            totalRemoved += removed;
            files.Add(new FileDiffStat(
                Path.GetFileName(fp.SourceFilePath),
                ResolveRelativeDisplayPath(fp.SourceFilePath, workspaceRoot),
                added,
                removed));
        }

        return new DiffSummaryAttachment(
            ProposalId: batch.BatchId,
            Files: files,
            TotalAdded: totalAdded,
            TotalRemoved: totalRemoved);
    }

    private static string ResolveRelativeDisplayPath(string path, string? workspaceRoot)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        if (!string.IsNullOrWhiteSpace(workspaceRoot) && Path.IsPathRooted(path))
        {
            try
            {
                return Path.GetRelativePath(workspaceRoot, path);
            }
            catch
            {
                // Fall back to original path.
            }
        }

        return path;
    }

    private static string[] SplitLines(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return Array.Empty<string>();
        }

        return text.Replace("\r\n", "\n", StringComparison.Ordinal)
                   .Replace('\r', '\n')
                   .Split('\n');
    }

    private static List<DiffOp> ComputeLcsOps(string[] a, string[] b)
    {
        int n = a.Length;
        int m = b.Length;
        var dp = new int[n + 1, m + 1];

        for (int i = n - 1; i >= 0; i--)
        {
            for (int j = m - 1; j >= 0; j--)
            {
                dp[i, j] = string.Equals(a[i], b[j], StringComparison.Ordinal)
                    ? dp[i + 1, j + 1] + 1
                    : Math.Max(dp[i + 1, j], dp[i, j + 1]);
            }
        }

        var ops = new List<DiffOp>(n + m);
        int x = 0;
        int y = 0;
        while (x < n && y < m)
        {
            if (string.Equals(a[x], b[y], StringComparison.Ordinal))
            {
                ops.Add(new DiffOp(OpKind.Equal, x, y));
                x++;
                y++;
            }
            else if (dp[x + 1, y] >= dp[x, y + 1])
            {
                ops.Add(new DiffOp(OpKind.Delete, x, y));
                x++;
            }
            else
            {
                ops.Add(new DiffOp(OpKind.Insert, x, y));
                y++;
            }
        }

        while (x < n)
        {
            ops.Add(new DiffOp(OpKind.Delete, x, y));
            x++;
        }

        while (y < m)
        {
            ops.Add(new DiffOp(OpKind.Insert, x, y));
            y++;
        }

        return ops;
    }

    private enum OpKind { Equal, Delete, Insert }
    private readonly record struct DiffOp(OpKind Kind, int OldIndex, int NewIndex);
}
