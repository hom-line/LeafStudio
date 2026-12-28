// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Text.RegularExpressions;

namespace LeafStem.Engine.Terminal;

/// <summary>
/// Represents a clickable file/line hyperlink parsed from a single terminal output line.
/// </summary>
public sealed record TerminalFileLink(
    int StartIndex,
    int Length,
    string DisplayText,
    string RawPath,
    string ResolvedPath,
    int LineNumber,
    int ColumnNumber,
    string FormatKind,
    bool IsTempRunScript);

/// <summary>
/// Pure C# parser that detects clickable error &amp; stack-trace file links in terminal output:
/// - Python traceback: <c>File "&lt;path&gt;", line &lt;N&gt;</c>
/// - C# / MSBuild: <c>&lt;path&gt;(&lt;line&gt;,&lt;col&gt;):</c> and <c>in &lt;path&gt;:line &lt;N&gt;</c>
/// - MATLAB: <c>Error in &lt;script&gt; (line &lt;N&gt;)</c>
/// - Generic local path with line number: <c>&lt;path&gt;:&lt;line&gt;</c> or <c>&lt;path&gt;:&lt;line&gt;:&lt;col&gt;</c>
/// </summary>
public static partial class TerminalLinkParser
{
    // 1. Python traceback: File "C:\foo\bar.py", line 42
    [GeneratedRegex(@"File\s+""(?<path>[^""]+)"",\s*line\s+(?<line>\d+)", RegexOptions.Compiled)]
    private static partial Regex PythonTracebackRegex();

    // 2. C# / MSBuild: C:\foo\Bar.cs(12,5): or Program.cs(12):
    [GeneratedRegex(@"(?<full>(?<path>(?:[A-Za-z]:\\|\\\\|\.{0,2}[\\/])?[^\r\n:*?""<>|()]+\.[A-Za-z0-9_]{1,10})\((?<line>\d+)(?:,(?<col>\d+))?\))(?=\s*:|\s|$)", RegexOptions.Compiled)]
    private static partial Regex MsBuildRegex();

    // 3. .NET stack trace: in C:\foo\Bar.cs:line 88
    [GeneratedRegex(@"\bin\s+(?<full>(?<path>(?:[A-Za-z]:\\|\\\\|/)?[^\r\n*?""<>|]+\.[A-Za-z0-9_]{1,10}):line\s+(?<line>\d+))", RegexOptions.Compiled)]
    private static partial Regex DotNetStackTraceRegex();

    // 4. MATLAB: Error in my_script (line 15)  or  Error in pkg/my_func>sub (line 7)
    [GeneratedRegex(@"Error\s+in\s+(?<full>(?<target>[A-Za-z0-9_./\\-]+)(?:>[A-Za-z0-9_]+)?\s*\(line\s+(?<line>\d+)\))", RegexOptions.Compiled)]
    private static partial Regex MatlabErrorRegex();

    // 5. Generic local path:line[:col] (e.g. src/app.py:25, C:\proj\main.cs:10:4, ./test.m:7)
    // Negative lookbehind prevents matching URLs (http://, https://)
    [GeneratedRegex(@"(?<![A-Za-z0-9_:/\\])(?<full>(?<path>(?:[A-Za-z]:[\\/]|\.{1,2}[\\/]|/)?[^\s:*?""<>|()\[\]]+\.[A-Za-z][A-Za-z0-9_]{0,9}):(?<line>\d+)(?::(?<col>\d+))?)(?!\d)", RegexOptions.Compiled)]
    private static partial Regex GenericPathLineRegex();

    public static IReadOnlyList<TerminalFileLink> ParseLinks(string? line, string? workspaceRoot = null)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return Array.Empty<TerminalFileLink>();
        }

        var results = new List<TerminalFileLink>();

        void TryAdd(int start, int length, string rawPath, int lineNum, int colNum, string formatKind)
        {
            if (length <= 0 || start < 0 || start + length > line.Length || lineNum <= 0)
            {
                return;
            }

            // Skip overlaps with higher-priority matches
            int end = start + length;
            foreach (var existing in results)
            {
                int exEnd = existing.StartIndex + existing.Length;
                if (start < exEnd && end > existing.StartIndex)
                {
                    return;
                }
            }

            // Ignore URLs
            if (rawPath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                rawPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                rawPath.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            string resolved = ResolvePath(rawPath, workspaceRoot, formatKind == "MATLAB");
            bool isTempRun = IsTempRunPath(resolved) || IsTempRunPath(rawPath);

            results.Add(new TerminalFileLink(
                StartIndex: start,
                Length: length,
                DisplayText: line.Substring(start, length),
                RawPath: rawPath,
                ResolvedPath: resolved,
                LineNumber: lineNum,
                ColumnNumber: Math.Max(1, colNum),
                FormatKind: formatKind,
                IsTempRunScript: isTempRun));
        }

        // Priority 1: Python Traceback
        foreach (Match m in PythonTracebackRegex().Matches(line))
        {
            if (int.TryParse(m.Groups["line"].Value, out int ln))
            {
                TryAdd(m.Index, m.Length, m.Groups["path"].Value.Trim(), ln, 1, "Python");
            }
        }

        // Priority 2: .NET StackTrace ("in <path>:line <N>")
        foreach (Match m in DotNetStackTraceRegex().Matches(line))
        {
            if (int.TryParse(m.Groups["line"].Value, out int ln))
            {
                var fullGrp = m.Groups["full"];
                TryAdd(fullGrp.Index, fullGrp.Length, m.Groups["path"].Value.Trim(), ln, 1, "DotNet");
            }
        }

        // Priority 3: MSBuild ("<path>(<line>,<col>):")
        foreach (Match m in MsBuildRegex().Matches(line))
        {
            if (int.TryParse(m.Groups["line"].Value, out int ln))
            {
                int col = m.Groups["col"].Success && int.TryParse(m.Groups["col"].Value, out int c) ? c : 1;
                var fullGrp = m.Groups["full"];
                TryAdd(fullGrp.Index, fullGrp.Length, m.Groups["path"].Value.Trim(), ln, col, "MSBuild");
            }
        }

        // Priority 4: MATLAB ("Error in <script> (line <N>)")
        foreach (Match m in MatlabErrorRegex().Matches(line))
        {
            if (int.TryParse(m.Groups["line"].Value, out int ln))
            {
                var fullGrp = m.Groups["full"];
                string target = m.Groups["target"].Value.Trim();
                TryAdd(fullGrp.Index, fullGrp.Length, target, ln, 1, "MATLAB");
            }
        }

        // Priority 5: Generic "<path>:<line>[:<col>]"
        foreach (Match m in GenericPathLineRegex().Matches(line))
        {
            if (int.TryParse(m.Groups["line"].Value, out int ln))
            {
                int col = m.Groups["col"].Success && int.TryParse(m.Groups["col"].Value, out int c) ? c : 1;
                var fullGrp = m.Groups["full"];
                string path = m.Groups["path"].Value.Trim();

                // Guard against URL prefixes like "https://example.com:8080"
                int prefixStart = Math.Max(0, fullGrp.Index - 8);
                string prefix = line.Substring(prefixStart, fullGrp.Index - prefixStart);
                if (prefix.Contains("://", StringComparison.Ordinal))
                {
                    continue;
                }

                TryAdd(fullGrp.Index, fullGrp.Length, path, ln, col, "Generic");
            }
        }

        results.Sort((a, b) => a.StartIndex.CompareTo(b.StartIndex));
        return results;
    }

    private static string ResolvePath(string rawPath, string? workspaceRoot, bool isMatlabTarget)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return string.Empty;
        }

        string candidate = rawPath.Trim();
        if (isMatlabTarget && !candidate.EndsWith(".m", StringComparison.OrdinalIgnoreCase))
        {
            candidate += ".m";
        }

        try
        {
            if (Path.IsPathRooted(candidate))
            {
                return Path.GetFullPath(candidate);
            }

            if (!string.IsNullOrWhiteSpace(workspaceRoot))
            {
                string combined = Path.GetFullPath(Path.Combine(workspaceRoot, candidate));
                if (File.Exists(combined) || !isMatlabTarget)
                {
                    return combined;
                }

                // For MATLAB scripts nested in workspace subfolders, locate first matching filename if directory exists
                if (Directory.Exists(workspaceRoot))
                {
                    string fileName = Path.GetFileName(candidate);
                    var found = Directory.EnumerateFiles(workspaceRoot, fileName, SearchOption.AllDirectories).FirstOrDefault();
                    if (!string.IsNullOrWhiteSpace(found))
                    {
                        return found;
                    }
                }

                return combined;
            }
        }
        catch
        {
            // Keep raw candidate on invalid path chars
        }

        return candidate;
    }

    private static bool IsTempRunPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        return path.Contains("temp_run", StringComparison.OrdinalIgnoreCase) ||
               path.Contains("leaf_run_", StringComparison.OrdinalIgnoreCase) ||
               path.Contains("leaf_cell_", StringComparison.OrdinalIgnoreCase) ||
               path.Contains("leaf_varprobe_", StringComparison.OrdinalIgnoreCase);
    }
}
