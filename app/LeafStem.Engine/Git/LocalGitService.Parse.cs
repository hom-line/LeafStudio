// From Leaf Stem v5.4.0 (3cade0c), S6.60; S6.73: the status of -z, the counts and line ends of a block. What reads git's output, apart from what runs git.
namespace LeafStem.Engine.Git;

public sealed partial class LocalGitService
{
    /// <summary>S6.73: <c>git status --porcelain=v1 -b -z</c>: entries end with NUL; a rename or copy is followed by its old name.</summary>
    public static GitStatusSnapshot ParsePorcelainV1StatusZ(string workspaceRoot, string output)
    {
        string fullRoot = string.IsNullOrWhiteSpace(workspaceRoot) ? string.Empty : Path.GetFullPath(workspaceRoot);
        string branchName = "HEAD";
        string? upstream = null;
        bool noCommits = false;
        var changes = new List<GitFileChange>();
        string[] parts = (output ?? string.Empty).Split('\0');
        for (int i = 0; i < parts.Length; i++)
        {
            string entry = parts[i];
            if (entry.Length == 0) continue;
            if (entry.StartsWith("## ", StringComparison.Ordinal))
            {
                string header = entry[3..].Trim();
                if (header.StartsWith("No commits yet on ", StringComparison.Ordinal)) { noCommits = true; header = header["No commits yet on ".Length..]; }
                int dots = header.IndexOf("...", StringComparison.Ordinal);
                if (dots >= 0) { branchName = header[..dots].Trim(); upstream = header[(dots + 3)..].Trim(); }
                else branchName = header.Trim();
                continue;
            }
            if (entry.Length < 4) continue;
            char indexCode = entry[0], workTreeCode = entry[1];
            string relPath = entry[3..];
            string? oldPath = null;
            if ((indexCode is 'R' or 'C' || workTreeCode is 'R' or 'C') && i + 1 < parts.Length) oldPath = parts[++i];          // the old name follows
            string fullPath = string.IsNullOrEmpty(fullRoot) ? relPath : Path.GetFullPath(Path.Combine(fullRoot, relPath.Replace('/', Path.DirectorySeparatorChar)));
            if (indexCode == '?' && workTreeCode == '?')
            {
                changes.Add(new GitFileChange(relPath, fullPath, "??", IsStaged: false));
                continue;
            }
            if (indexCode == '!') continue;
            if (indexCode == 'U' || workTreeCode == 'U' || indexCode == 'A' && workTreeCode == 'A' || indexCode == 'D' && workTreeCode == 'D')
            {
                changes.Add(new GitFileChange(relPath, fullPath, "U", IsStaged: false));          // not merged: one entry, never as staged
                continue;
            }
            if (indexCode != ' ') changes.Add(new GitFileChange(relPath, fullPath, indexCode.ToString(), IsStaged: true, oldPath));
            if (workTreeCode != ' ') changes.Add(new GitFileChange(relPath, fullPath, workTreeCode.ToString(), IsStaged: false, oldPath));
        }
        return new GitStatusSnapshot(true, branchName, upstream, changes, noCommits ? "no-commits" : null);
    }

    /// <summary>
    /// Pure parser for <c>git diff --unified=0 --no-color</c> output into line-level gutter hunks.
    /// </summary>
    public static IReadOnlyList<GitLineDiffHunk> ParseUnifiedZeroDiff(string diffOutput)
    {
        if (string.IsNullOrWhiteSpace(diffOutput)) return Array.Empty<GitLineDiffHunk>();

        var hunks = new List<GitLineDiffHunk>();
        // S6.73: git ends its own lines with LF; a CR before it belongs to the file's line (CRLF), so it is kept
        string[] lines = diffOutput.Split('\n');

        int i = 0;
        while (i < lines.Length)
        {
            string line = lines[i];
            if (!line.StartsWith("@@ ", StringComparison.Ordinal))
            {
                i++;
                continue;
            }

            if (!TryParseHunkHeader(line, out int oldStart, out int oldCount, out int newStart, out int newCount))
            {
                i++;
                continue;
            }

            var origLines = new List<string>();
            var addedLines = new List<string>();
            bool oldNoNewline = false, newNoNewline = false;
            char last = ' ';
            i++;
            // S6.73: by the counts of the header: a line 「--- x」 of the text is a line, not a file's header
            while (i < lines.Length)
            {
                string bodyLine = lines[i];
                if (bodyLine.StartsWith('\\'))          // 「\ No newline at end of file」: of the line just before
                {
                    if (last == '-') oldNoNewline = true;
                    else if (last == '+') newNoNewline = true;
                    i++;
                    continue;
                }
                if (origLines.Count < oldCount && bodyLine.StartsWith('-')) { origLines.Add(bodyLine[1..]); last = '-'; }
                else if (addedLines.Count < newCount && bodyLine.StartsWith('+')) { addedLines.Add(bodyLine[1..]); last = '+'; }
                else break;
                i++;
            }

            GitLineDiffKind kind;
            int startLine;
            int endLine;
            if (oldCount == 0 && newCount > 0)
            {
                kind = GitLineDiffKind.Added;
                startLine = Math.Max(1, newStart);
                endLine = Math.Max(startLine, newStart + newCount - 1);
            }
            else if (oldCount > 0 && newCount == 0)
            {
                kind = GitLineDiffKind.Deleted;
                startLine = Math.Max(1, newStart);
                endLine = startLine;
            }
            else
            {
                kind = GitLineDiffKind.Modified;
                startLine = Math.Max(1, newStart);
                endLine = Math.Max(startLine, newStart + Math.Max(1, newCount) - 1);
            }

            hunks.Add(new GitLineDiffHunk(
                Kind: kind,
                StartLine: startLine,
                EndLine: endLine,
                OldStartLine: oldStart,
                OldCount: oldCount,
                NewStartLine: newStart,
                NewCount: newCount,
                OriginalLines: origLines,
                AddedLines: addedLines,
                OldNoNewline: oldNoNewline,
                NewNoNewline: newNoNewline));
        }

        return hunks;
    }

    /// <summary>
    /// Pure single-hunk revert algorithm: restores the affected line range in <paramref name="currentText"/>
    /// back to <see cref="GitLineDiffHunk.OriginalLines"/> while preserving original newline style.
    /// </summary>
    public static string ApplyRevertHunk(string currentText, GitLineDiffHunk hunk)
    {
        if (hunk is null) return currentText ?? string.Empty;

        string text = currentText ?? string.Empty;
        string newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        bool hadTrailingNewline = text.EndsWith("\n", StringComparison.Ordinal);

        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        var lineList = normalized.Split('\n').ToList();
        if (hadTrailingNewline && lineList.Count > 0 && lineList[^1].Length == 0)
        {
            lineList.RemoveAt(lineList.Count - 1);
        }

        if (hunk.Kind == GitLineDiffKind.Added)
        {
            int removeIdx = Math.Clamp(hunk.NewStartLine - 1, 0, lineList.Count);
            int removeCount = Math.Clamp(hunk.NewCount, 0, lineList.Count - removeIdx);
            if (removeCount > 0)
            {
                lineList.RemoveRange(removeIdx, removeCount);
            }
        }
        else if (hunk.Kind == GitLineDiffKind.Deleted)
        {
            int insertIdx = Math.Clamp(hunk.NewStartLine, 0, lineList.Count);
            lineList.InsertRange(insertIdx, hunk.OriginalLines.Select(l => l.TrimEnd('\r')));
        }
        else
        {
            int replaceIdx = Math.Clamp(hunk.NewStartLine - 1, 0, lineList.Count);
            int removeCount = Math.Clamp(hunk.NewCount, 0, lineList.Count - replaceIdx);
            if (removeCount > 0)
            {
                lineList.RemoveRange(replaceIdx, removeCount);
            }
            lineList.InsertRange(replaceIdx, hunk.OriginalLines.Select(l => l.TrimEnd('\r')));
        }

        string joined = string.Join(newline, lineList);
        if (hadTrailingNewline && lineList.Count > 0)
        {
            joined += newline;
        }
        return joined;
    }

    private static bool TryParseHunkHeader(
        string header,
        out int oldStart,
        out int oldCount,
        out int newStart,
        out int newCount)
    {
        oldStart = oldCount = newStart = newCount = 0;
        int endMarker = header.IndexOf(" @@", 3, StringComparison.Ordinal);
        if (endMarker < 0) return false;

        string span = header[3..endMarker].Trim();
        string[] parts = span.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return false;

        return TryParseRangeToken(parts[0], '-', out oldStart, out oldCount) &&
               TryParseRangeToken(parts[1], '+', out newStart, out newCount);
    }

    private static bool TryParseRangeToken(string token, char prefix, out int start, out int count)
    {
        start = count = 0;
        if (string.IsNullOrEmpty(token) || token[0] != prefix) return false;

        string body = token[1..];
        int comma = body.IndexOf(',');
        if (comma < 0)
        {
            if (!int.TryParse(body, out start)) return false;
            count = 1;
            return true;
        }

        return int.TryParse(body[..comma], out start) &&
               int.TryParse(body[(comma + 1)..], out count);
    }
}
