// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Text.RegularExpressions;

namespace LeafStem.Engine.Terminal;

/// <summary>
/// Pure static parser extracting structured compile/runtime diagnostics from terminal output.
/// Supports MSBuild/C# (`path(line,col): error CS1234: msg`) and Python (`File "path", line N`).
/// </summary>
public static class BuildErrorParser
{
    private static readonly Regex MsBuildRegex = new(
        @"^\s*(?<file>(?:[A-Za-z]:)?[^:\r\n(]+?)\((?<line>\d+)(?:,\d+(?:,\d+,\d+)?)?\):\s*(?<sev>error|warning)\s+(?<code>[A-Za-z0-9_]+):\s*(?<msg>.+?)(?:\s+\[[^\]]+\])?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex PythonTraceRegex = new(
        @"^\s*File\s+""(?<file>[^""]+)"",\s*line\s+(?<line>\d+)(?:,\s*in\s+(?<msg>.+))?$",
        RegexOptions.Compiled);

    public static TerminalDiagnosticItem? TryParseLine(string? line, string? workspaceRoot = null)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        var ms = MsBuildRegex.Match(line);
        if (ms.Success)
        {
            string rawPath = ms.Groups["file"].Value.Trim();
            string resolved = ResolvePath(rawPath, workspaceRoot);
            int lineNum = int.TryParse(ms.Groups["line"].Value, out int ln) ? ln : 1;
            string sev = ms.Groups["sev"].Value.ToLowerInvariant();
            string code = ms.Groups["code"].Value.Trim();
            string msg = ms.Groups["msg"].Value.Trim();
            return new TerminalDiagnosticItem(resolved, lineNum, sev, code, msg);
        }

        var py = PythonTraceRegex.Match(line);
        if (py.Success)
        {
            string rawPath = py.Groups["file"].Value.Trim();
            string resolved = ResolvePath(rawPath, workspaceRoot);
            int lineNum = int.TryParse(py.Groups["line"].Value, out int ln) ? ln : 1;
            string msg = py.Groups["msg"].Success ? py.Groups["msg"].Value.Trim() : "Python traceback";
            return new TerminalDiagnosticItem(resolved, lineNum, "error", "PY", msg);
        }

        return null;
    }

    public static IReadOnlyList<TerminalDiagnosticItem> ParseOutput(IEnumerable<string> lines, string? workspaceRoot = null)
    {
        var results = new List<TerminalDiagnosticItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string line in lines)
        {
            var item = TryParseLine(line, workspaceRoot);
            if (item is null) continue;

            string key = $"{item.FilePath}:{item.LineNumber}:{item.Code}:{item.Message}";
            if (seen.Add(key))
            {
                results.Add(item);
            }
        }

        return results;
    }

    private static string ResolvePath(string rawPath, string? workspaceRoot)
    {
        if (Path.IsPathRooted(rawPath) || string.IsNullOrWhiteSpace(workspaceRoot))
        {
            return rawPath;
        }

        try
        {
            return Path.GetFullPath(Path.Combine(workspaceRoot, rawPath));
        }
        catch
        {
            return rawPath;
        }
    }
}
