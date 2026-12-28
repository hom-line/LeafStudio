// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Text.RegularExpressions;
using LeafStem.Core.Models;

namespace LeafStem.Engine.Testing;

/// <summary>
/// v5.4.0-A 離線測試探索器：純 C# 掃描工作區，找出 C# (xUnit / NUnit / MSTest) 與
/// Python (pytest / unittest) 測試方法與精準行號。完全不啟動外部程序、不連網，只讀取檔案內容。
/// </summary>
public sealed class LocalTestDiscoveryService
{
    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", "node_modules", ".git", "__pycache__", ".venv", "venv", "site-packages", ".vs", ".idea"
    };

    private const long MaxFileBytes = 1_500_000;

    // --- C# ---------------------------------------------------------------------------------
    private static readonly Regex NamespaceRegex = new(@"^\s*namespace\s+(?<ns>[\w.]+)", RegexOptions.Compiled);
    private static readonly Regex ClassRegex = new(@"\b(?:class|struct)\s+(?<name>\w+)", RegexOptions.Compiled);
    private static readonly Regex TestAttributeRegex = new(
        @"(?<![\w.])(?:Xunit\.)?(?<attr>Fact|Theory|TestMethod|DataTestMethod|TestCase|Test)(?![\w])",
        RegexOptions.Compiled);
    private static readonly Regex MethodRegex = new(
        @"^\s*(?:(?:public|private|protected|internal|static|async|virtual|override|sealed|new|unsafe)\s+)*[\w<>\[\],.?]+\s+(?<name>\w+)\s*(?:<[^>]*>)?\s*\(",
        RegexOptions.Compiled);
    private static readonly Regex StringLiteralRegex = new("\"(?:[^\"\\\\]|\\\\.)*\"|'(?:[^'\\\\]|\\\\.)'", RegexOptions.Compiled);

    // --- Python -----------------------------------------------------------------------------
    private static readonly Regex PyClassRegex = new(@"^class\s+(?<name>\w+)\s*(?:\((?<bases>[^)]*)\))?\s*:", RegexOptions.Compiled);
    private static readonly Regex PyTopFuncRegex = new(@"^(?:async\s+)?def\s+(?<name>test_\w*)\s*\(", RegexOptions.Compiled);
    private static readonly Regex PyMethodRegex = new(@"^(?:async\s+)?def\s+(?<name>test\w*)\s*\(", RegexOptions.Compiled);

    /// <summary>全工作區掃描。</summary>
    public IReadOnlyList<DiscoveredTestCase> DiscoverWorkspace(string workspaceRoot, CancellationToken cancellationToken = default)
    {
        var results = new List<DiscoveredTestCase>();
        if (string.IsNullOrWhiteSpace(workspaceRoot) || !Directory.Exists(workspaceRoot))
        {
            return results;
        }

        var csprojCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in EnumerateCandidateFiles(workspaceRoot, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.AddRange(DiscoverFile(file, workspaceRoot, csprojCache));
        }

        return Sort(results);
    }

    /// <summary>單檔探索（讀取磁碟內容）。</summary>
    public IReadOnlyList<DiscoveredTestCase> DiscoverFile(string filePath, string? workspaceRoot = null)
        => DiscoverFile(filePath, workspaceRoot, null);

    private IReadOnlyList<DiscoveredTestCase> DiscoverFile(string filePath, string? workspaceRoot, Dictionary<string, string>? csprojCache)
    {
        try
        {
            if (!File.Exists(filePath) || new FileInfo(filePath).Length > MaxFileBytes)
            {
                return Array.Empty<DiscoveredTestCase>();
            }

            string ext = Path.GetExtension(filePath);
            if (!ext.Equals(".cs", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".py", StringComparison.OrdinalIgnoreCase))
            {
                return Array.Empty<DiscoveredTestCase>();
            }

            return DiscoverFromContent(filePath, File.ReadAllText(filePath), workspaceRoot, csprojCache);
        }
        catch
        {
            return Array.Empty<DiscoveredTestCase>();
        }
    }

    /// <summary>由記憶體內容探索（供編輯器行號槽即時反映未存檔變更）。</summary>
    public IReadOnlyList<DiscoveredTestCase> DiscoverFromContent(string filePath, string content, string? workspaceRoot = null)
        => DiscoverFromContent(filePath, content, workspaceRoot, null);

    private IReadOnlyList<DiscoveredTestCase> DiscoverFromContent(string filePath, string content, string? workspaceRoot, Dictionary<string, string>? csprojCache)
    {
        if (string.IsNullOrEmpty(content) || string.IsNullOrWhiteSpace(filePath))
        {
            return Array.Empty<DiscoveredTestCase>();
        }

        string ext = Path.GetExtension(filePath);
        if (ext.Equals(".cs", StringComparison.OrdinalIgnoreCase))
        {
            return DiscoverCSharp(filePath, content, csprojCache);
        }

        if (ext.Equals(".py", StringComparison.OrdinalIgnoreCase))
        {
            return DiscoverPython(filePath, content);
        }

        return Array.Empty<DiscoveredTestCase>();
    }

    /// <summary>存檔時單檔增量重掃：只替換該檔的測試，並保留同 Id 測試的既有執行結果。</summary>
    public IReadOnlyList<DiscoveredTestCase> RescanFile(
        IReadOnlyList<DiscoveredTestCase> existing,
        string filePath,
        string? workspaceRoot = null)
    {
        string full = SafeFullPath(filePath);
        // codex674 #14: two overloads of the same name have the same id: the first is kept
        var previous = existing.Where(t => PathEquals(t.FilePath, full)).GroupBy(t => t.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var rescanned = DiscoverFile(full, workspaceRoot).Select(t =>
            previous.TryGetValue(t.Id, out var old)
                ? t with { Status = old.Status, DurationMs = old.DurationMs, ErrorMessage = old.ErrorMessage, StackTrace = old.StackTrace }
                : t);

        var merged = existing.Where(t => !PathEquals(t.FilePath, full)).Concat(rescanned).ToList();
        return Sort(merged);
    }

    /// <summary>該路徑是否可能含測試（副檔名與檔名快速判斷）。</summary>
    public static bool IsCandidateExtension(string? path)
    {
        string ext = Path.GetExtension(path ?? string.Empty);
        return ext.Equals(".cs", StringComparison.OrdinalIgnoreCase) || ext.Equals(".py", StringComparison.OrdinalIgnoreCase);
    }

    // ================================ C# ====================================================

    private IReadOnlyList<DiscoveredTestCase> DiscoverCSharp(string filePath, string content, Dictionary<string, string>? csprojCache)
    {
        if (!content.Contains('[') || !TestAttributeRegex.IsMatch(content))
        {
            return Array.Empty<DiscoveredTestCase>();
        }

        string full = SafeFullPath(filePath);
        string project = FindOwningCsproj(full, csprojCache);
        var list = new List<DiscoveredTestCase>();

        string ns = string.Empty;
        var classStack = new Stack<(string Name, int Depth)>();
        string? pendingClass = null;
        int depth = 0;
        TestFrameworkKind? pendingFramework = null;

        string[] lines = content.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string code = StripLine(lines[i]);
            string trimmed = code.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            var nsMatch = NamespaceRegex.Match(code);
            if (nsMatch.Success)
            {
                ns = nsMatch.Groups["ns"].Value;
            }

            string remainder = trimmed;
            if (trimmed.StartsWith('['))
            {
                remainder = ConsumeAttributes(trimmed, out string attributeText);
                var am = TestAttributeRegex.Match(attributeText);
                if (am.Success)
                {
                    pendingFramework = MapFramework(am.Groups["attr"].Value);
                }
            }

            var cm = ClassRegex.Match(remainder);
            bool isClass = cm.Success;

            if (pendingFramework is not null && remainder.Length > 0)
            {
                var mm = isClass ? Match.Empty : MethodRegex.Match(remainder);
                if (mm.Success)
                {
                    string className = string.Join("+", classStack.Reverse().Select(c => c.Name));
                    string method = mm.Groups["name"].Value;
                    string fqn = string.Join(".", new[] { ns, className, method }.Where(s => s.Length > 0));
                    list.Add(new DiscoveredTestCase
                    {
                        Id = DiscoveredTestCase.BuildId(full, fqn),
                        Framework = pendingFramework.Value,
                        FilePath = full,
                        Line = i + 1,
                        ClassName = className,
                        MethodName = method,
                        FullyQualifiedName = fqn,
                        ProjectOrRootPath = project
                    });
                }

                pendingFramework = null;
            }

            if (isClass)
            {
                pendingClass = cm.Groups["name"].Value;
            }

            foreach (char ch in code)
            {
                if (ch == '{')
                {
                    depth++;
                    if (pendingClass is not null)
                    {
                        classStack.Push((pendingClass, depth));
                        pendingClass = null;
                    }
                }
                else if (ch == '}')
                {
                    if (classStack.Count > 0 && classStack.Peek().Depth == depth)
                    {
                        classStack.Pop();
                    }

                    depth = Math.Max(0, depth - 1);
                }
            }
        }

        return list;
    }

    private static TestFrameworkKind MapFramework(string attr) => attr switch
    {
        "Fact" or "Theory" => TestFrameworkKind.DotNetXUnit,
        "TestMethod" or "DataTestMethod" => TestFrameworkKind.DotNetMsTest,
        _ => TestFrameworkKind.DotNetNUnit
    };

    private static string StripLine(string line)
    {
        string s = line.TrimEnd('\r');
        s = StringLiteralRegex.Replace(s, "\"\"");
        int c = s.IndexOf("//", StringComparison.Ordinal);
        return c >= 0 ? s[..c] : s;
    }

    /// <summary>吃掉行首連續的 [..][..] 屬性群組，回傳剩餘程式碼並輸出屬性文字。</summary>
    private static string ConsumeAttributes(string text, out string attributeText)
    {
        var sb = new System.Text.StringBuilder();
        string rest = text.TrimStart();
        while (rest.StartsWith('['))
        {
            int bracket = 0;
            int end = -1;
            for (int k = 0; k < rest.Length; k++)
            {
                if (rest[k] == '[') bracket++;
                else if (rest[k] == ']')
                {
                    bracket--;
                    if (bracket == 0)
                    {
                        end = k;
                        break;
                    }
                }
            }

            if (end < 0)
            {
                sb.Append(rest);
                rest = string.Empty;
                break;
            }

            sb.Append(rest, 0, end + 1).Append(' ');
            rest = rest[(end + 1)..].TrimStart();
        }

        attributeText = sb.ToString();
        return rest;
    }

    private static string FindOwningCsproj(string filePath, Dictionary<string, string>? cache)
    {
        string? dir = Path.GetDirectoryName(filePath);
        var visited = new List<string>();
        string result = string.Empty;
        while (!string.IsNullOrEmpty(dir))
        {
            if (cache is not null && cache.TryGetValue(dir, out var cached))
            {
                result = cached;
                break;
            }

            visited.Add(dir);
            try
            {
                string? proj = Directory.EnumerateFiles(dir, "*.csproj", SearchOption.TopDirectoryOnly).FirstOrDefault();
                if (proj is not null)
                {
                    result = proj;
                    break;
                }
            }
            catch
            {
                // ignore unreadable directories
            }

            dir = Path.GetDirectoryName(dir);
        }

        if (cache is not null)
        {
            foreach (string v in visited) cache[v] = result;
        }

        return result;
    }

    // ================================ Python ================================================

    private IReadOnlyList<DiscoveredTestCase> DiscoverPython(string filePath, string content)
    {
        string name = Path.GetFileName(filePath);
        bool nameMatches = (name.StartsWith("test_", StringComparison.OrdinalIgnoreCase) || name.EndsWith("_test.py", StringComparison.OrdinalIgnoreCase));
        if (!nameMatches && !content.Contains("TestCase", StringComparison.Ordinal))
        {
            return Array.Empty<DiscoveredTestCase>();
        }

        string full = SafeFullPath(filePath);
        string root = FindPythonRoot(full);
        string module = BuildPythonModule(full, root);
        bool usesUnittest = content.Contains("unittest", StringComparison.Ordinal);

        var list = new List<DiscoveredTestCase>();
        string? currentClass = null;
        bool currentIsTestClass = false;
        int classBodyIndent = -1;

        string[] lines = content.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string raw = lines[i].TrimEnd('\r');
            string trimmed = raw.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            int indent = 0;
            foreach (char ch in raw)
            {
                if (ch == ' ') indent++;
                else if (ch == '\t') indent += 4;
                else break;
            }

            if (indent == 0)
            {
                if (trimmed.StartsWith('@') || trimmed.StartsWith(')') || trimmed.StartsWith(']'))
                {
                    continue;
                }

                var cm = PyClassRegex.Match(trimmed);
                if (cm.Success)
                {
                    currentClass = cm.Groups["name"].Value;
                    string bases = cm.Groups["bases"].Value;
                    currentIsTestClass = currentClass.StartsWith("Test", StringComparison.Ordinal) || bases.Contains("TestCase", StringComparison.Ordinal);
                    classBodyIndent = -1;
                    continue;
                }

                currentClass = null;
                var fm = PyTopFuncRegex.Match(trimmed);
                if (fm.Success)
                {
                    list.Add(BuildPython(full, root, module, i + 1, string.Empty, fm.Groups["name"].Value, usesUnittest));
                }

                continue;
            }

            if (currentClass is null || !currentIsTestClass)
            {
                continue;
            }

            if (classBodyIndent < 0)
            {
                classBodyIndent = indent;
            }

            if (indent == classBodyIndent)
            {
                var mm = PyMethodRegex.Match(trimmed);
                if (mm.Success)
                {
                    list.Add(BuildPython(full, root, module, i + 1, currentClass, mm.Groups["name"].Value, usesUnittest));
                }
            }
        }

        return list;
    }

    private static DiscoveredTestCase BuildPython(string full, string root, string module, int line, string className, string method, bool usesUnittest)
    {
        string fqn = string.Join(".", new[] { module, className, method }.Where(s => s.Length > 0));
        return new DiscoveredTestCase
        {
            Id = DiscoveredTestCase.BuildId(full, fqn),
            Framework = usesUnittest && className.Length > 0 ? TestFrameworkKind.PythonUnittest : TestFrameworkKind.PythonPytest,
            FilePath = full,
            Line = line,
            ClassName = className,
            MethodName = method,
            FullyQualifiedName = fqn,
            ProjectOrRootPath = root
        };
    }

    /// <summary>往上尋找最上層「無 __init__.py」之目錄，作為 Python 模組根。</summary>
    public static string FindPythonRoot(string filePath)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        while (!string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, "__init__.py")))
        {
            string? parent = Path.GetDirectoryName(dir);
            if (string.IsNullOrEmpty(parent)) break;
            dir = parent;
        }

        return dir ?? string.Empty;
    }

    public static string BuildPythonModule(string filePath, string root)
    {
        string rel;
        try
        {
            rel = Path.GetRelativePath(root, filePath);
        }
        catch
        {
            rel = Path.GetFileName(filePath);
        }

        rel = Path.ChangeExtension(rel, null) ?? rel;
        return rel.Replace('\\', '.').Replace('/', '.').Trim('.');
    }

    // ================================ Shared ================================================

    private static IEnumerable<string> EnumerateCandidateFiles(string root, CancellationToken ct)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            string dir = pending.Pop();
            IEnumerable<string> files;
            IEnumerable<string> subDirs;
            try
            {
                files = Directory.EnumerateFiles(dir).ToList();
                subDirs = Directory.EnumerateDirectories(dir).ToList();
            }
            catch
            {
                continue;
            }

            foreach (string f in files)
            {
                if (IsCandidateExtension(f)) yield return f;
            }

            foreach (string d in subDirs)
            {
                string name = Path.GetFileName(d);
                if (SkippedDirectories.Contains(name)) continue;
                try
                {
                    if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue;
                }
                catch
                {
                    continue;
                }

                pending.Push(d);
            }
        }
    }

    private static List<DiscoveredTestCase> Sort(List<DiscoveredTestCase> list)
        => list.OrderBy(t => t.FilePath, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Line).ToList();

    private static string SafeFullPath(string path)
    {
        try { return Path.GetFullPath(path); } catch { return path; }
    }

    private static bool PathEquals(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
