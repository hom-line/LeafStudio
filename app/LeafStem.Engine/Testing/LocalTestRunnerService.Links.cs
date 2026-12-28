// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using LeafStem.Engine.Terminal;

namespace LeafStem.Engine.Testing;

public sealed partial class LocalTestRunnerService
{
    /// <summary>以 <see cref="TerminalLinkParser"/> 解析失敗堆疊，回傳可跳轉且檔案存在的連結（去重）。</summary>
    public static IReadOnlyList<TerminalFileLink> ExtractStackLinks(string? stackTrace, string? workspaceRoot = null)
    {
        var links = new List<TerminalFileLink>();
        if (string.IsNullOrWhiteSpace(stackTrace)) return links;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in stackTrace.Split('\n'))
        {
            foreach (var link in TerminalLinkParser.ParseLinks(line.TrimEnd('\r'), workspaceRoot))
            {
                if (string.IsNullOrWhiteSpace(link.ResolvedPath) || !File.Exists(link.ResolvedPath)) continue;
                if (seen.Add($"{link.ResolvedPath}:{link.LineNumber}")) links.Add(link);
            }
        }

        return links;
    }
}
