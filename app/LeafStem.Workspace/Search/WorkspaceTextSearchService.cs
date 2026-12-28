// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Text;
using System.Text.RegularExpressions;
using LeafStem.Core.Security;

namespace LeafStem.Orchestrator.Search;

public sealed record FuzzyFileMatch(
    string FilePath,
    string FileName,
    string RelativePath,
    double Score,
    bool IsRecent);

public sealed record FileSearchMatch(
    int LineNumber,
    int Column,
    string LineText,
    int MatchLength);

public sealed record FileSearchMatchGroup(
    string FilePath,
    string RelativePath,
    IReadOnlyList<FileSearchMatch> Matches);

public sealed record WorkspaceSearchOptions(
    string Query,
    bool CaseSensitive = false,
    bool WholeWord = false,
    bool UseRegex = false,
    string? FileFilter = null,
    int MaxMatches = 500);

public sealed record WorkspaceSearchResult(
    IReadOnlyList<FileSearchMatchGroup> Groups,
    int TotalMatches,
    bool Truncated,
    string? ErrorMessage = null);

/// <summary>
/// Pure C# offline workspace file fuzzy matcher (Ctrl+P) and cross-file exact/regex text search engine (Ctrl+Shift+F).
/// Shares the same blacklist &amp; 2 MiB limits as <see cref="LocalFolderBm25Index"/> and registers every scanned file
/// with <see cref="ReadOnlySourceGuard"/>.
/// </summary>
public sealed class WorkspaceTextSearchService
{
    public const long MaxFileSizeBytes = 2L * 1024 * 1024; // 2 MiB
    public const int DefaultMaxMatches = 500;

    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", ".git", "node_modules", ".vs", ".idea", ".quarantine"
    };

    private static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".pdb", ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".ico", ".webp",
        ".pdf", ".zip", ".7z", ".tar", ".gz", ".gguf", ".bin", ".mp3", ".mp4", ".wav", ".ttf", ".woff", ".woff2"
    };

    private readonly ReadOnlySourceGuard _sourceGuard;

    public WorkspaceTextSearchService(ReadOnlySourceGuard sourceGuard)
    {
        _sourceGuard = sourceGuard ?? throw new ArgumentNullException(nameof(sourceGuard));
    }

    public IReadOnlyList<FuzzyFileMatch> FuzzySearchFiles(
        string rootFolder,
        string? query,
        IReadOnlyList<string>? recentFiles = null,
        int maxResults = 60)
    {
        if (string.IsNullOrWhiteSpace(rootFolder) || !Directory.Exists(rootFolder))
        {
            return Array.Empty<FuzzyFileMatch>();
        }

        string fullRoot = Path.GetFullPath(rootFolder);
        var recentRank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (recentFiles is not null)
        {
            for (int i = 0; i < recentFiles.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(recentFiles[i]))
                {
                    string norm = Path.GetFullPath(recentFiles[i]);
                    recentRank.TryAdd(norm, i);
                }
            }
        }

        string trimmedQuery = (query ?? string.Empty).Trim();
        var results = new List<FuzzyFileMatch>();

        foreach (string filePath in EnumerateEligibleFiles(fullRoot))
        {
            string normalized = _sourceGuard.RegisterProtectedSource(filePath);
            string fileName = Path.GetFileName(normalized);
            string relPath = Path.GetRelativePath(fullRoot, normalized);
            bool isRecent = recentRank.TryGetValue(normalized, out int recentIdx);

            if (string.IsNullOrEmpty(trimmedQuery))
            {
                double baseScore = isRecent ? 1000.0 - recentIdx : 0.0;
                results.Add(new FuzzyFileMatch(normalized, fileName, relPath, baseScore, isRecent));
                continue;
            }

            double fileNameScore = ScoreFuzzySubsequence(fileName, trimmedQuery);
            double relPathScore = ScoreFuzzySubsequence(relPath, trimmedQuery) * 0.75;
            double best = Math.Max(fileNameScore, relPathScore);
            if (best <= 0)
            {
                continue;
            }

            if (isRecent)
            {
                best += Math.Max(10.0, 50.0 - recentIdx * 3.0);
            }

            results.Add(new FuzzyFileMatch(normalized, fileName, relPath, best, isRecent));
        }

        return results
            .OrderByDescending(r => r.Score)
            .ThenBy(r => r.FileName.Length)
            .ThenBy(r => r.RelativePath, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Max(1, maxResults))
            .ToList();
    }

    public Task<WorkspaceSearchResult> SearchContentAsync(
        string rootFolder,
        WorkspaceSearchOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(rootFolder) || !Directory.Exists(rootFolder) || string.IsNullOrEmpty(options.Query))
        {
            return Task.FromResult(new WorkspaceSearchResult(Array.Empty<FileSearchMatchGroup>(), 0, false));
        }

        return Task.Run(() => SearchContentCore(rootFolder, options, cancellationToken), cancellationToken);
    }

    private WorkspaceSearchResult SearchContentCore(
        string rootFolder,
        WorkspaceSearchOptions options,
        CancellationToken cancellationToken)
    {
        Regex matcher;
        try
        {
            string pattern = options.UseRegex ? options.Query : Regex.Escape(options.Query);
            if (options.WholeWord)
            {
                pattern = $@"\b(?:{pattern})\b";
            }

            var regexOpts = RegexOptions.Compiled;
            if (!options.CaseSensitive)
            {
                regexOpts |= RegexOptions.IgnoreCase;
            }

            matcher = new Regex(pattern, regexOpts, TimeSpan.FromSeconds(2));
        }
        catch (ArgumentException ex)
        {
            return new WorkspaceSearchResult(
                Array.Empty<FileSearchMatchGroup>(),
                0,
                false,
                $"正規表達式語法錯誤：{ex.Message}");
        }

        var filterRegexes = BuildFileFilterRegexes(options.FileFilter);
        string fullRoot = Path.GetFullPath(rootFolder);
        int maxMatches = options.MaxMatches > 0 ? options.MaxMatches : DefaultMaxMatches;

        var groups = new List<FileSearchMatchGroup>();
        int totalMatches = 0;
        bool truncated = false;

        foreach (string filePath in EnumerateEligibleFiles(fullRoot))
        {
            cancellationToken.ThrowIfCancellationRequested();

            string relPath = Path.GetRelativePath(fullRoot, filePath);
            if (filterRegexes.Count > 0 && !MatchesAnyFilter(Path.GetFileName(filePath), relPath, filterRegexes))
            {
                continue;
            }

            string normalized = _sourceGuard.RegisterProtectedSource(filePath);
            string[] lines;
            try
            {
                string raw = File.ReadAllText(normalized, Encoding.UTF8);
                lines = raw.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
            }
            catch
            {
                continue;
            }

            var fileMatches = new List<FileSearchMatch>();
            for (int lineIdx = 0; lineIdx < lines.Length; lineIdx++)
            {
                string line = lines[lineIdx];
                if (string.IsNullOrEmpty(line)) continue;

                MatchCollection matches;
                try
                {
                    matches = matcher.Matches(line);
                }
                catch (RegexMatchTimeoutException)
                {
                    continue;
                }

                foreach (Match m in matches)
                {
                    if (m.Length == 0) continue;

                    fileMatches.Add(new FileSearchMatch(
                        LineNumber: lineIdx + 1,
                        Column: m.Index + 1,
                        LineText: line.Trim(),
                        MatchLength: m.Length));

                    totalMatches++;
                    if (totalMatches >= maxMatches)
                    {
                        truncated = true;
                        break;
                    }
                }

                if (truncated) break;
            }

            if (fileMatches.Count > 0)
            {
                groups.Add(new FileSearchMatchGroup(normalized, relPath, fileMatches));
            }

            if (truncated) break;
        }

        return new WorkspaceSearchResult(groups, totalMatches, truncated);
    }

    /// <summary>
    /// Scores fuzzy subsequence match (e.g., "mwcs" -> "MainWindow.axaml.cs", "diffvm" -> "DiffReviewViewModel.cs").
    /// Rewards prefix matches, consecutive character streaks, and CamelCase / separator boundaries.
    /// </summary>
    public static double ScoreFuzzySubsequence(string target, string query)
    {
        if (string.IsNullOrEmpty(target) || string.IsNullOrEmpty(query))
        {
            return 0;
        }

        if (string.Equals(target, query, StringComparison.OrdinalIgnoreCase))
        {
            return 500;
        }

        int qIdx = 0;
        int prevMatchIdx = -2;
        int consecutive = 0;
        double score = 0;

        for (int tIdx = 0; tIdx < target.Length && qIdx < query.Length; tIdx++)
        {
            if (char.ToLowerInvariant(target[tIdx]) != char.ToLowerInvariant(query[qIdx]))
            {
                continue;
            }

            double charScore = 10.0;

            // Prefix / start of string bonus
            if (tIdx == 0)
            {
                charScore += 28.0;
            }

            // Consecutive match streak bonus
            if (tIdx == prevMatchIdx + 1)
            {
                consecutive++;
                charScore += 18.0 + consecutive * 4.0;
            }
            else
            {
                consecutive = 0;
            }

            // Word / CamelCase / extension boundary bonus (e.g. MainWindow.axaml.cs -> M, W, a, c)
            if (tIdx > 0)
            {
                char prev = target[tIdx - 1];
                bool isSeparator = prev is '.' or '_' or '-' or '/' or '\\' or ' ';
                bool isCamelBoundary = char.IsUpper(target[tIdx]) && char.IsLower(prev);
                if (isSeparator || isCamelBoundary)
                {
                    charScore += 22.0;
                }
            }

            score += charScore;
            prevMatchIdx = tIdx;
            qIdx++;
        }

        if (qIdx < query.Length)
        {
            return 0; // Not all query chars matched in order
        }

        // Direct substring bonus
        if (target.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            score += 45.0;
            if (target.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            {
                score += 40.0;
            }
        }

        // Mild preference for tighter/shorter targets
        score -= target.Length * 0.25;
        return Math.Max(1.0, score);
    }

    private static List<Regex> BuildFileFilterRegexes(string? fileFilter)
    {
        var list = new List<Regex>();
        if (string.IsNullOrWhiteSpace(fileFilter))
        {
            return list;
        }

        string[] parts = fileFilter.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (string part in parts)
        {
            string regexPattern = "^" + Regex.Escape(part).Replace("\\*", ".*").Replace("\\?", ".") + "$";
            list.Add(new Regex(regexPattern, RegexOptions.IgnoreCase | RegexOptions.Compiled));
        }

        return list;
    }

    private static bool MatchesAnyFilter(string fileName, string relPath, List<Regex> filters)
    {
        foreach (var rx in filters)
        {
            if (rx.IsMatch(fileName) || rx.IsMatch(relPath))
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<string> EnumerateEligibleFiles(string rootFolder)
    {
        var pending = new Stack<string>();
        pending.Push(rootFolder);

        while (pending.Count > 0)
        {
            string current = pending.Pop();

            IEnumerable<string> subDirs;
            try
            {
                subDirs = Directory.EnumerateDirectories(current);
            }
            catch
            {
                continue;
            }

            foreach (string dir in subDirs)
            {
                string dirName = Path.GetFileName(dir);
                if (!IgnoredDirectories.Contains(dirName))
                {
                    pending.Push(dir);
                }
            }

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(current);
            }
            catch
            {
                continue;
            }

            foreach (string file in files)
            {
                string ext = Path.GetExtension(file);
                if (BinaryExtensions.Contains(ext))
                {
                    continue;
                }

                try
                {
                    var info = new FileInfo(file);
                    if (info.Length == 0 || info.Length > MaxFileSizeBytes)
                    {
                        continue;
                    }
                }
                catch
                {
                    continue;
                }

                yield return file;
            }
        }
    }
}
