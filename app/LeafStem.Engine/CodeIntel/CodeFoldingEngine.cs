// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Text;
using System.Text.RegularExpressions;
using LeafStem.Core.Models;

namespace LeafStem.Engine.CodeIntel;

public enum FoldRegionKind
{
    Class,
    Function,
    Block,
    Comment,
    Region,
    Section,
    Imports
}

/// <summary>
/// Represents a foldable 1-based line span [StartLine..EndLine] where EndLine &gt; StartLine.
/// </summary>
public sealed record FoldableRegion(
    int StartLine,
    int EndLine,
    FoldRegionKind Kind,
    string HeaderLabel)
{
    public int LineCount => Math.Max(0, EndLine - StartLine + 1);
    public int HiddenLineCount => Math.Max(0, EndLine - StartLine);
}

/// <summary>
/// A single visible line rendered in the editor projection, preserving its exact 1-based logical line number.
/// </summary>
public sealed record VisibleLineEntry(
    int VisualIndex,
    int LogicalLineNumber,
    string Text,
    bool IsFoldableStart,
    bool IsCollapsedHeader,
    int HiddenLineCount,
    FoldableRegion? Region);

/// <summary>
/// Pure C# multi-strategy code folding region analyzer supporting:
/// - AST / CodeStructureService nodes (Class, Function, Method, AsyncFunction, MatlabSection)
/// - Indentation languages (Python, YAML)
/// - Brace languages (C#, C++, JS/TS, Java, Kotlin, Go, Rust, JSON, CSS) + #region/#endregion
/// - MATLAB (function/if/for/while/switch/try..end and %% sections)
/// - Multi-line comments and docstrings (/* ... */, """ ... """, ''' ... ''', %{ ... %})
/// </summary>
public static class CodeFoldingEngine
{
    public static IReadOnlyList<FoldableRegion> ComputeFoldableRegions(
        string? sourceCode,
        string? extension,
        IReadOnlyList<CodeSymbolNode>? structureSymbols = null)
    {
        if (string.IsNullOrEmpty(sourceCode))
        {
            return Array.Empty<FoldableRegion>();
        }

        string normalized = sourceCode.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');          // S6.61: also the line ends of old files
        string[] lines = normalized.Split('\n');
        if (lines.Length < 2)
        {
            return Array.Empty<FoldableRegion>();
        }

        string ext = NormalizeExt(extension);
        var candidates = new List<FoldableRegion>();

        // 1. Structure / AST symbols first (highest semantic priority)
        if (structureSymbols is { Count: > 0 })
        {
            CollectFromSymbols(structureSymbols, lines, candidates);
        }

        // 2. Language-specific structural regions + consecutive top imports + multiline () / []
        CollectConsecutiveImports(lines, ext, candidates);

        if (ext is ".py" or ".pyw" or ".yml" or ".yaml")
        {
            CollectIndentationBlocks(lines, isPython: ext is ".py" or ".pyw", candidates);
            if (ext is ".py" or ".pyw")
            {
                CollectPythonTripleQuotedBlocks(lines, candidates);
                CollectMultilineParenAndBracketBlocks(lines, isPython: true, candidates);
            }
        }
        else if (ext == ".m")
        {
            CollectMatlabBlocks(lines, candidates);
        }
        else if (IsBraceLanguage(ext))
        {
            CollectBraceAndRegionBlocks(lines, candidates);
            CollectMultilineParenAndBracketBlocks(lines, isPython: false, candidates);
            CollectCStyleBlockComments(lines, candidates);
        }
        else if (ext is ".xml" or ".axaml" or ".xaml" or ".html" or ".htm" or ".csproj")
        {
            CollectIndentationBlocks(lines, isPython: false, candidates);
        }

        // 3. Deduplicate by StartLine (prefer Class/Function/Region/Section > Comment > Block, and wider span)
        var byStart = new Dictionary<int, FoldableRegion>();
        foreach (var reg in candidates)
        {
            if (reg.StartLine < 1 || reg.EndLine > lines.Length || reg.EndLine <= reg.StartLine)
            {
                continue;
            }

            if (!byStart.TryGetValue(reg.StartLine, out var existing) ||
                GetKindPriority(reg.Kind) > GetKindPriority(existing.Kind) ||
                (GetKindPriority(reg.Kind) == GetKindPriority(existing.Kind) && reg.EndLine > existing.EndLine))
            {
                byStart[reg.StartLine] = reg;
            }
        }

        return byStart.Values
            .OrderBy(r => r.StartLine)
            .ThenByDescending(r => r.EndLine)
            .ToList();
    }

    private static int GetKindPriority(FoldRegionKind kind) => kind switch
    {
        FoldRegionKind.Class => 6,
        FoldRegionKind.Function => 5,
        FoldRegionKind.Imports => 5,
        FoldRegionKind.Region => 4,
        FoldRegionKind.Section => 4,
        FoldRegionKind.Comment => 3,
        _ => 2
    };

    private static void CollectConsecutiveImports(string[] lines, string ext, List<FoldableRegion> output)
    {
        bool isPython = ext is ".py" or ".pyw";
        bool isCSharp = ext == ".cs";
        bool isImportLang = isPython || isCSharp || ext is ".js" or ".jsx" or ".ts" or ".tsx" or ".mjs" or ".go" or ".rs" or ".java" or ".kt";
        if (!isImportLang) return;

        bool IsImportLine(string trimmed)
        {
            if (isPython) return trimmed.StartsWith("import ", StringComparison.Ordinal) || trimmed.StartsWith("from ", StringComparison.Ordinal);
            if (isCSharp) return trimmed.StartsWith("using ", StringComparison.Ordinal) && trimmed.EndsWith(';') && !trimmed.StartsWith("using var ", StringComparison.Ordinal);
            if (ext == ".rs") return trimmed.StartsWith("use ", StringComparison.Ordinal) || trimmed.StartsWith("pub use ", StringComparison.Ordinal);
            return trimmed.StartsWith("import ", StringComparison.Ordinal);
        }

        bool IsAllowedGap(string trimmed)
        {
            if (trimmed.Length == 0) return true;
            if (isPython) return trimmed.StartsWith('#');
            return trimmed.StartsWith("//", StringComparison.Ordinal);
        }

        int blockStart = -1;
        int lastImportLine = -1;
        int importLineCount = 0;
        int gapStreak = 0;

        void Flush()
        {
            if (blockStart > 0 && lastImportLine > blockStart && (lastImportLine - blockStart + 1) >= 3 && importLineCount >= 2)
            {
                output.Add(new FoldableRegion(blockStart, lastImportLine, FoldRegionKind.Imports, "imports"));
            }
            blockStart = -1;
            lastImportLine = -1;
            importLineCount = 0;
            gapStreak = 0;
        }

        for (int i = 0; i < lines.Length; i++)
        {
            string trimmed = lines[i].Trim();
            if (IsImportLine(trimmed))
            {
                if (blockStart < 0) blockStart = i + 1;
                lastImportLine = i + 1;
                importLineCount++;
                gapStreak = 0;
            }
            else if (blockStart > 0 && IsAllowedGap(trimmed) && gapStreak < 1)
            {
                gapStreak++;
            }
            else
            {
                Flush();
            }
        }

        Flush();
    }

    private static void CollectMultilineParenAndBracketBlocks(string[] lines, bool isPython, List<FoldableRegion> output)
    {
        var stack = new Stack<(char OpenChar, int StartLine, string Header)>();
        bool inBlockComment = false;
        bool inTripleDouble = false;
        bool inTripleSingle = false;

        for (int i = 0; i < lines.Length; i++)
        {
            string raw = lines[i];
            int lineNum = i + 1;
            string trimmed = raw.Trim();
            int pos = 0;

            while (pos < raw.Length)
            {
                if (inTripleDouble || inTripleSingle)
                {
                    string delim = inTripleDouble ? "\"\"\"" : "'''";
                    int endTriple = raw.IndexOf(delim, pos, StringComparison.Ordinal);
                    if (endTriple < 0) break;
                    inTripleDouble = false;
                    inTripleSingle = false;
                    pos = endTriple + 3;
                    continue;
                }

                if (inBlockComment)
                {
                    int closeCmt = raw.IndexOf("*/", pos, StringComparison.Ordinal);
                    if (closeCmt < 0) break;
                    inBlockComment = false;
                    pos = closeCmt + 2;
                    continue;
                }

                char c = raw[pos];
                if (isPython && c == '#') break;
                if (!isPython && c == '/' && pos + 1 < raw.Length)
                {
                    if (raw[pos + 1] == '/') break;
                    if (raw[pos + 1] == '*') { inBlockComment = true; pos += 2; continue; }
                }

                if (isPython && (c is '"' or '\''))
                {
                    if (pos + 2 < raw.Length && raw[pos + 1] == c && raw[pos + 2] == c)
                    {
                        if (c == '"') inTripleDouble = true;
                        else inTripleSingle = true;
                        pos += 3;
                        continue;
                    }
                }

                if (c is '"' or '\'' or '`')
                {
                    char q = c;
                    pos++;
                    while (pos < raw.Length && raw[pos] != q)
                    {
                        if (raw[pos] == '\\') pos += 2;
                        else pos++;
                    }
                    if (pos < raw.Length) pos++;
                    continue;
                }

                if (c is '(' or '[')
                {
                    stack.Push((c, lineNum, TruncateHeader(trimmed)));
                }
                else if (c is ')' or ']')
                {
                    char expected = c == ')' ? '(' : '[';
                    if (stack.Count > 0 && stack.Peek().OpenChar == expected)
                    {
                        var (_, sLine, hdr) = stack.Pop();
                        // Require >= 3 lines spanned (e.g. FLAGS = dict(\n  ...\n))
                        if ((lineNum - sLine + 1) >= 3)
                        {
                            output.Add(new FoldableRegion(sLine, lineNum, FoldRegionKind.Block, hdr));
                        }
                    }
                }

                pos++;
            }
        }
    }

    private static void CollectFromSymbols(
        IReadOnlyList<CodeSymbolNode> symbols,
        string[] lines,
        List<FoldableRegion> output)
    {
        foreach (var sym in symbols)
        {
            if (sym.EndLine > sym.Line && sym.Line >= 1 && sym.EndLine <= lines.Length)
            {
                FoldRegionKind? kind = sym.Kind switch
                {
                    CodeSymbolKind.Class => FoldRegionKind.Class,
                    CodeSymbolKind.Function or CodeSymbolKind.Method or CodeSymbolKind.AsyncFunction => FoldRegionKind.Function,
                    CodeSymbolKind.MatlabSection => FoldRegionKind.Section,
                    _ => null
                };

                if (kind.HasValue)
                {
                    output.Add(new FoldableRegion(
                        sym.Line,
                        sym.EndLine,
                        kind.Value,
                        sym.Name));
                }
            }

            if (sym.Children.Count > 0)
            {
                CollectFromSymbols(sym.Children, lines, output);
            }
        }
    }

    private static void CollectIndentationBlocks(string[] lines, bool isPython, List<FoldableRegion> output)
    {
        int[] indents = [.. lines.Select(l => string.IsNullOrWhiteSpace(l) ? -1 : ComputeIndent(l))];          // S6.61: once, not for each block
        for (int i = 0; i < lines.Length - 1; i++)
        {
            string raw = lines[i];
            string trimmed = raw.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;

            string codeBeforeComment = StripHashCommentOutsideQuotes(trimmed).TrimEnd();
            if (isPython && !codeBeforeComment.EndsWith(':')) continue;
            if (!isPython && !codeBeforeComment.EndsWith(':') && !codeBeforeComment.EndsWith('>')) continue;

            int baseIndent = ComputeIndent(raw);
            int lastChildIdx = -1;

            for (int j = i + 1; j < lines.Length; j++)
            {
                int nextIndent = indents[j];
                if (nextIndent < 0) continue;

                if (nextIndent > baseIndent)
                {
                    lastChildIdx = j;
                }
                else
                {
                    break;
                }
            }

            if (lastChildIdx > i)
            {
                FoldRegionKind kind = FoldRegionKind.Block;
                if (isPython)
                {
                    if (trimmed.StartsWith("class ", StringComparison.Ordinal)) kind = FoldRegionKind.Class;
                    else if (trimmed.StartsWith("def ", StringComparison.Ordinal) || trimmed.StartsWith("async def ", StringComparison.Ordinal)) kind = FoldRegionKind.Function;
                }

                output.Add(new FoldableRegion(i + 1, lastChildIdx + 1, kind, TruncateHeader(trimmed)));
            }
        }
    }

    private static void CollectPythonTripleQuotedBlocks(string[] lines, List<FoldableRegion> output)
    {
        int startLine = -1;
        string? activeDelim = null;

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (activeDelim is null)
            {
                if (CountToken(line, "\"\"\"") % 2 == 1)
                {
                    activeDelim = "\"\"\"";
                    startLine = i + 1;
                }
                else if (CountToken(line, "'''") % 2 == 1)
                {
                    activeDelim = "'''";
                    startLine = i + 1;
                }
            }
            else if (CountToken(line, activeDelim) % 2 == 1)
            {
                int endLine = i + 1;
                if (endLine > startLine)
                {
                    output.Add(new FoldableRegion(startLine, endLine, FoldRegionKind.Comment, "docstring"));
                }
                activeDelim = null;
                startLine = -1;
            }
        }
    }

    private static void CollectBraceAndRegionBlocks(string[] lines, List<FoldableRegion> output)
    {
        var braceStack = new Stack<(char OpenChar, int StartLine, string Header)>();
        var regionStack = new Stack<(int StartLine, string Label)>();
        bool inBlockComment = false;

        for (int i = 0; i < lines.Length; i++)
        {
            string raw = lines[i];
            int lineNum = i + 1;
            string trimmed = raw.Trim();

            if (!inBlockComment)
            {
                var regionStart = Regex.Match(trimmed, @"^#region\b(.*)$", RegexOptions.IgnoreCase);
                if (regionStart.Success)
                {
                    string lbl = regionStart.Groups[1].Value.Trim();
                    regionStack.Push((lineNum, string.IsNullOrEmpty(lbl) ? "#region" : lbl));
                    continue;
                }

                if (Regex.IsMatch(trimmed, @"^#endregion\b", RegexOptions.IgnoreCase) && regionStack.Count > 0)
                {
                    var (rStart, rLabel) = regionStack.Pop();
                    if (lineNum > rStart)
                    {
                        output.Add(new FoldableRegion(rStart, lineNum, FoldRegionKind.Region, rLabel));
                    }
                    continue;
                }
            }

            // Scan line skipping strings and comments
            int pos = 0;
            while (pos < raw.Length)
            {
                if (inBlockComment)
                {
                    int closeIdx = raw.IndexOf("*/", pos, StringComparison.Ordinal);
                    if (closeIdx < 0) break;
                    inBlockComment = false;
                    pos = closeIdx + 2;
                    continue;
                }

                char c = raw[pos];
                if (c == '/' && pos + 1 < raw.Length)
                {
                    if (raw[pos + 1] == '/') break;
                    if (raw[pos + 1] == '*')
                    {
                        inBlockComment = true;
                        pos += 2;
                        continue;
                    }
                }

                if (c is '"' or '\'' or '`')
                {
                    char q = c;
                    pos++;
                    while (pos < raw.Length && raw[pos] != q)
                    {
                        if (raw[pos] == '\\') pos += 2;
                        else pos++;
                    }
                    if (pos < raw.Length) pos++;
                    continue;
                }

                if (c is '{' or '[')
                {
                    // Allman style: if line is just '{', attach fold start to the previous non-empty declaration line!
                    int attachLine = lineNum;
                    string header = trimmed;
                    if (trimmed == "{" && i > 0)
                    {
                        int prev = i - 1;
                        while (prev >= 0 && string.IsNullOrWhiteSpace(lines[prev])) prev--;
                        if (prev >= 0)
                        {
                            attachLine = prev + 1;
                            header = lines[prev].Trim();
                        }
                    }

                    braceStack.Push((c, attachLine, TruncateHeader(header)));
                }
                else if (c is '}' or ']')
                {
                    char expectedOpen = c == '}' ? '{' : '[';
                    if (braceStack.Count > 0 && braceStack.Peek().OpenChar == expectedOpen)
                    {
                        var (_, startLn, header) = braceStack.Pop();
                        if (lineNum > startLn)
                        {
                            FoldRegionKind kind = InferBraceKind(header);
                            output.Add(new FoldableRegion(startLn, lineNum, kind, header));
                        }
                    }
                }

                pos++;
            }
        }
    }

    private static void CollectCStyleBlockComments(string[] lines, List<FoldableRegion> output)
    {
        int startLine = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (startLine < 0)
            {
                int openIdx = line.IndexOf("/*", StringComparison.Ordinal);
                if (openIdx >= 0)
                {
                    int closeIdx = line.IndexOf("*/", openIdx + 2, StringComparison.Ordinal);
                    if (closeIdx < 0)
                    {
                        startLine = i + 1;
                    }
                }
            }
            else if (line.Contains("*/", StringComparison.Ordinal))
            {
                int endLine = i + 1;
                if (endLine > startLine)
                {
                    output.Add(new FoldableRegion(startLine, endLine, FoldRegionKind.Comment, "/* ... */"));
                }
                startLine = -1;
            }
        }
    }

    private static void CollectMatlabBlocks(string[] lines, List<FoldableRegion> output)
    {
        var blockStack = new Stack<(int StartLine, FoldRegionKind Kind, string Header)>();
        int activeSectionStart = -1;
        string activeSectionLabel = string.Empty;
        int blockCommentStart = -1;

        for (int i = 0; i < lines.Length; i++)
        {
            string trimmed = lines[i].Trim();
            int lineNum = i + 1;

            if (blockCommentStart > 0)
            {
                if (trimmed.StartsWith("%}", StringComparison.Ordinal))
                {
                    if (lineNum > blockCommentStart)
                    {
                        output.Add(new FoldableRegion(blockCommentStart, lineNum, FoldRegionKind.Comment, "%{ ... %}"));
                    }
                    blockCommentStart = -1;
                }
                continue;
            }

            if (trimmed.StartsWith("%{", StringComparison.Ordinal))
            {
                blockCommentStart = lineNum;
                continue;
            }

            if (trimmed.StartsWith("%%", StringComparison.Ordinal))
            {
                if (activeSectionStart > 0 && lineNum - 1 > activeSectionStart)
                {
                    output.Add(new FoldableRegion(activeSectionStart, lineNum - 1, FoldRegionKind.Section, activeSectionLabel));
                }

                activeSectionStart = lineNum;
                activeSectionLabel = trimmed[2..].Trim();
                if (string.IsNullOrEmpty(activeSectionLabel)) activeSectionLabel = $"Section L{lineNum}";
                continue;
            }

            if (trimmed.Length == 0 || trimmed.StartsWith('%')) continue;

            string codeOnly = StripMatlabComment(trimmed).Trim();
            if (Regex.IsMatch(codeOnly, @"^end\b"))
            {
                if (blockStack.Count > 0)
                {
                    var (sLine, sKind, sHeader) = blockStack.Pop();
                    if (lineNum > sLine)
                    {
                        output.Add(new FoldableRegion(sLine, lineNum, sKind, sHeader));
                    }
                }
                continue;
            }

            var starter = Regex.Match(codeOnly, @"^(classdef|function|if|for|parfor|while|switch|try|properties|methods|events)\b");
            if (starter.Success && !Regex.IsMatch(codeOnly, @"\bend\s*;?\s*$"))
            {
                string kw = starter.Groups[1].Value;
                FoldRegionKind kind = kw switch
                {
                    "classdef" => FoldRegionKind.Class,
                    "function" => FoldRegionKind.Function,
                    _ => FoldRegionKind.Block
                };
                blockStack.Push((lineNum, kind, TruncateHeader(codeOnly)));
            }
        }

        if (activeSectionStart > 0 && lines.Length > activeSectionStart)
        {
            output.Add(new FoldableRegion(activeSectionStart, lines.Length, FoldRegionKind.Section, activeSectionLabel));
        }
    }

    private static FoldRegionKind InferBraceKind(string header)
    {
        if (Regex.IsMatch(header, @"\b(class|struct|interface|record|enum)\b")) return FoldRegionKind.Class;
        if (Regex.IsMatch(header, @"\b(function|func|fn|def)\b") || Regex.IsMatch(header, @"\([^)]*\)\s*$")) return FoldRegionKind.Function;
        return FoldRegionKind.Block;
    }

    private static bool IsBraceLanguage(string ext) =>
        ext is ".cs" or ".cpp" or ".cc" or ".cxx" or ".c" or ".h" or ".hpp" or ".hh"
            or ".js" or ".jsx" or ".mjs" or ".cjs" or ".ts" or ".tsx"
            or ".java" or ".kt" or ".kts" or ".go" or ".rs" or ".json" or ".jsonl"
            or ".css" or ".scss" or ".ps1";

    private static string NormalizeExt(string? ext)
    {
        if (string.IsNullOrWhiteSpace(ext)) return ".txt";
        return ext.StartsWith('.') ? ext.ToLowerInvariant() : "." + ext.ToLowerInvariant();
    }

    private static int ComputeIndent(string line)
    {
        int cols = 0;
        foreach (char c in line)
        {
            if (c == ' ') cols++;
            else if (c == '\t') cols += 4;
            else break;
        }
        return cols;
    }

    private static string StripHashCommentOutsideQuotes(string line)
    {
        bool inDouble = false;
        bool inSingle = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '\\') { i++; continue; }
            if (c == '"' && !inSingle) inDouble = !inDouble;
            else if (c == '\'' && !inDouble) inSingle = !inSingle;
            else if (c == '#' && !inDouble && !inSingle) return line[..i];
        }
        return line;
    }

    private static string StripMatlabComment(string line)
    {
        bool inQuote = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '\'')
            {
                if (!inQuote && i > 0 && (char.IsLetterOrDigit(line[i - 1]) || line[i - 1] is ')' or ']' or '}')) continue;
                inQuote = !inQuote;
            }
            else if (c == '%' && !inQuote) return line[..i];
        }
        return line;
    }

    private static int CountToken(string line, string token)
    {
        int count = 0;
        int idx = 0;
        while ((idx = line.IndexOf(token, idx, StringComparison.Ordinal)) >= 0)
        {
            count++;
            idx += token.Length;
        }
        return count;
    }

    private static string TruncateHeader(string text) =>
        text.Length <= 42 ? text : text[..39] + "...";
}

/// <summary>
/// Zero-data-loss document folding projection layer.
/// Always preserves <see cref="FullSourceText"/> intact for Ctrl+S, F5, Formatting, Find/Replace, and Tab Switching.
/// Automatically unfolds any collapsed region whose header line or hidden boundary is touched during editing.
/// </summary>
public sealed class FoldedDocumentProjection
{
    private string _fullSourceText = string.Empty;
    private string _extension = ".txt";
    private readonly HashSet<int> _collapsedStartLines = new();
    private List<FoldableRegion> _regions = new();
    private List<VisibleLineEntry> _visibleLines = new();
    private string _projectedDisplayText = string.Empty;

    public string FullSourceText => _fullSourceText;
    public IReadOnlyList<FoldableRegion> Regions => _regions;
    public IReadOnlySet<int> CollapsedStartLines => _collapsedStartLines;
    public IReadOnlyList<VisibleLineEntry> VisibleLines => _visibleLines;
    public string ProjectedDisplayText => _projectedDisplayText;
    public bool HasCollapsedRegions => _collapsedStartLines.Count > 0;

    public void UpdateSource(
        string? fullSourceText,
        string? extension,
        IReadOnlyList<CodeSymbolNode>? structureSymbols = null)
    {
        _fullSourceText = (fullSourceText ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal);
        _extension = string.IsNullOrWhiteSpace(extension) ? ".txt" : extension;
        _regions = CodeFoldingEngine.ComputeFoldableRegions(_fullSourceText, _extension, structureSymbols).ToList();

        // Prune collapsed start lines that no longer correspond to a valid region
        var validStarts = new HashSet<int>(_regions.Select(r => r.StartLine));
        _collapsedStartLines.RemoveWhere(ln => !validStarts.Contains(ln));

        RebuildProjection();
    }

    public bool ToggleFoldAtLine(int logicalStartLine)
    {
        if (!_regions.Any(r => r.StartLine == logicalStartLine))
        {
            return false;
        }

        if (!_collapsedStartLines.Add(logicalStartLine))
        {
            _collapsedStartLines.Remove(logicalStartLine);
        }

        RebuildProjection();
        return true;
    }

    public void FoldAll()
    {
        _collapsedStartLines.Clear();
        foreach (var reg in _regions)
        {
            _collapsedStartLines.Add(reg.StartLine);
        }

        RebuildProjection();
    }

    public void UnfoldAll()
    {
        if (_collapsedStartLines.Count == 0) return;
        _collapsedStartLines.Clear();
        RebuildProjection();
    }

    /// <summary>
    /// Folds the innermost foldable region containing <paramref name="logicalLine"/>.
    /// </summary>
    public bool FoldRegionContainingLine(int logicalLine)
    {
        var target = _regions
            .Where(r => r.StartLine <= logicalLine && logicalLine <= r.EndLine && !_collapsedStartLines.Contains(r.StartLine))
            .OrderByDescending(r => r.StartLine)
            .ThenBy(r => r.EndLine)
            .FirstOrDefault();

        if (target is null) return false;
        _collapsedStartLines.Add(target.StartLine);
        RebuildProjection();
        return true;
    }

    /// <summary>
    /// Unfolds the innermost collapsed region containing <paramref name="logicalLine"/> (including its header line).
    /// </summary>
    public bool UnfoldRegionContainingLine(int logicalLine)
    {
        var target = _regions
            .Where(r => r.StartLine <= logicalLine && logicalLine <= r.EndLine && _collapsedStartLines.Contains(r.StartLine))
            .OrderByDescending(r => r.StartLine)
            .FirstOrDefault();

        if (target is null) return false;
        _collapsedStartLines.Remove(target.StartLine);
        RebuildProjection();
        return true;
    }

    /// <summary>
    /// Ensures <paramref name="logicalLine"/> is visible by unfolding every enclosing collapsed region.
    /// Returns true if any collapsed region was unfolded.
    /// </summary>
    public bool EnsureLineVisible(int logicalLine)
    {
        bool unfoldedAny = false;
        foreach (var reg in _regions)
        {
            if (_collapsedStartLines.Contains(reg.StartLine) &&
                logicalLine > reg.StartLine &&
                logicalLine <= reg.EndLine)
            {
                _collapsedStartLines.Remove(reg.StartLine);
                unfoldedAny = true;
            }
        }

        if (unfoldedAny)
        {
            RebuildProjection();
        }

        return unfoldedAny;
    }

    public int GetVisualIndexForLogicalLine(int logicalLine)
    {
        for (int i = 0; i < _visibleLines.Count; i++)
        {
            if (_visibleLines[i].LogicalLineNumber == logicalLine)
            {
                return i;
            }

            if (_visibleLines[i].LogicalLineNumber > logicalLine)
            {
                return Math.Max(0, i - 1);
            }
        }

        return Math.Max(0, _visibleLines.Count - 1);
    }

    public int GetLogicalLineForVisualIndex(int visualIndex)
    {
        if (_visibleLines.Count == 0) return 1;
        int clamped = Math.Clamp(visualIndex, 0, _visibleLines.Count - 1);
        return _visibleLines[clamped].LogicalLineNumber;
    }

    /// <summary>
    /// Safely applies an edit made on the visual projected buffer back into <see cref="FullSourceText"/>
    /// WITHOUT EVER DELETING HIDDEN LINES inside collapsed blocks.
    /// If the user edits a collapsed header line or crosses a folded block boundary, that block is automatically unfolded.
    /// </summary>
    public string ApplyVisualTextEdit(string newVisualText, out bool autoExpandedCollapsedRegion)
    {
        autoExpandedCollapsedRegion = false;
        string normalizedNew = (newVisualText ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal);

        if (_collapsedStartLines.Count == 0)
        {
            _fullSourceText = normalizedNew;
            _regions = CodeFoldingEngine.ComputeFoldableRegions(_fullSourceText, _extension).ToList();
            RebuildProjection();
            return _fullSourceText;
        }

        string[] oldFullLines = _fullSourceText.Split('\n');
        string[] oldVisLines = _visibleLines.Select(v => v.Text).ToArray();
        string[] newVisLines = normalizedNew.Split('\n');

        // Build per-visible-row hidden suffix map (the exact hidden lines immediately following each collapsed header)
        var hiddenAfterVisualIdx = new Dictionary<int, List<string>>();
        foreach (var entry in _visibleLines)
        {
            if (entry.IsCollapsedHeader && entry.Region is not null)
            {
                var hidden = new List<string>(entry.HiddenLineCount);
                for (int ln = entry.Region.StartLine + 1; ln <= entry.Region.EndLine && ln <= oldFullLines.Length; ln++)
                {
                    hidden.Add(oldFullLines[ln - 1]);
                }
                hiddenAfterVisualIdx[entry.VisualIndex] = hidden;
            }
        }

        // Fast path: same visual line count (single or multi-line in-place edit)
        if (newVisLines.Length == oldVisLines.Length)
        {
            var rebuilt = new List<string>(oldFullLines.Length);
            var touchedHeaders = new HashSet<int>();

            for (int v = 0; v < newVisLines.Length; v++)
            {
                rebuilt.Add(newVisLines[v]);
                if (hiddenAfterVisualIdx.TryGetValue(v, out var hidden))
                {
                    if (!string.Equals(newVisLines[v], oldVisLines[v], StringComparison.Ordinal))
                    {
                        // User typed/edited on a collapsed header line -> auto-unfold this block!
                        touchedHeaders.Add(_visibleLines[v].LogicalLineNumber);
                        autoExpandedCollapsedRegion = true;
                    }

                    rebuilt.AddRange(hidden);
                }
            }

            foreach (int h in touchedHeaders)
            {
                _collapsedStartLines.Remove(h);
            }

            _fullSourceText = string.Join("\n", rebuilt);
            _regions = CodeFoldingEngine.ComputeFoldableRegions(_fullSourceText, _extension).ToList();
            RebuildProjection();
            return _fullSourceText;
        }

        // General path: lines were inserted or deleted (Enter, Backspace across newline, paste)
        int prefix = 0;
        while (prefix < oldVisLines.Length && prefix < newVisLines.Length &&
               string.Equals(oldVisLines[prefix], newVisLines[prefix], StringComparison.Ordinal))
        {
            prefix++;
        }

        int oldSuffix = oldVisLines.Length - 1;
        int newSuffix = newVisLines.Length - 1;
        while (oldSuffix >= prefix && newSuffix >= prefix &&
               string.Equals(oldVisLines[oldSuffix], newVisLines[newSuffix], StringComparison.Ordinal))
        {
            oldSuffix--;
            newSuffix--;
        }

        var merged = new List<string>(oldFullLines.Length + Math.Max(0, newVisLines.Length - oldVisLines.Length));
        var nextCollapsed = new HashSet<int>();

        // 1. Unchanged prefix visual lines + their hidden blocks
        for (int v = 0; v < prefix; v++)
        {
            int newLogicalLine = merged.Count + 1;
            merged.Add(newVisLines[v]);
            if (hiddenAfterVisualIdx.TryGetValue(v, out var hidden))
            {
                nextCollapsed.Add(newLogicalLine);
                merged.AddRange(hidden);
            }
        }

        // 2. Modified middle span: emit new visual lines AND preserve ALL hidden lines from any affected collapsed blocks (auto-unfolded!)
        for (int v = prefix; v <= newSuffix; v++)
        {
            merged.Add(newVisLines[v]);
        }

        for (int oldV = prefix; oldV <= oldSuffix; oldV++)
        {
            if (hiddenAfterVisualIdx.TryGetValue(oldV, out var hidden))
            {
                // Preserve hidden lines 100% and auto-unfold so user sees them immediately!
                merged.AddRange(hidden);
                autoExpandedCollapsedRegion = true;
            }
        }

        // 3. Unchanged suffix visual lines + their hidden blocks (with shifted logical line numbers)
        int suffixCount = oldVisLines.Length - 1 - oldSuffix;
        for (int s = 0; s < suffixCount; s++)
        {
            int oldV = oldSuffix + 1 + s;
            int newV = newSuffix + 1 + s;
            int newLogicalLine = merged.Count + 1;
            merged.Add(newVisLines[newV]);
            if (hiddenAfterVisualIdx.TryGetValue(oldV, out var hidden))
            {
                nextCollapsed.Add(newLogicalLine);
                merged.AddRange(hidden);
            }
        }

        _fullSourceText = string.Join("\n", merged);
        _collapsedStartLines.Clear();
        foreach (int ln in nextCollapsed) _collapsedStartLines.Add(ln);
        _regions = CodeFoldingEngine.ComputeFoldableRegions(_fullSourceText, _extension).ToList();
        var validStarts = new HashSet<int>(_regions.Select(r => r.StartLine));
        _collapsedStartLines.RemoveWhere(ln => !validStarts.Contains(ln));
        RebuildProjection();
        return _fullSourceText;
    }

    public string BuildGutterLineNumbersText()
    {
        if (_visibleLines.Count == 0) return "1";
        var sb = new StringBuilder(_visibleLines.Count * 4);
        for (int i = 0; i < _visibleLines.Count; i++)
        {
            if (i > 0) sb.Append('\n');
            sb.Append(_visibleLines[i].LogicalLineNumber);
        }

        return sb.ToString();
    }

    private void RebuildProjection()
    {
        string[] lines = _fullSourceText.Split('\n');
        var regionByStart = _regions.ToDictionary(r => r.StartLine);
        var visible = new List<VisibleLineEntry>(lines.Length);

        int ln = 1;
        while (ln <= lines.Length)
        {
            bool hasRegion = regionByStart.TryGetValue(ln, out var reg);
            bool isCollapsed = hasRegion && _collapsedStartLines.Contains(ln);

            visible.Add(new VisibleLineEntry(
                VisualIndex: visible.Count,
                LogicalLineNumber: ln,
                Text: lines[ln - 1],
                IsFoldableStart: hasRegion,
                IsCollapsedHeader: isCollapsed,
                HiddenLineCount: isCollapsed && reg is not null ? reg.HiddenLineCount : 0,
                Region: reg));

            if (isCollapsed && reg is not null)
            {
                ln = Math.Max(ln + 1, reg.EndLine + 1);
            }
            else
            {
                ln++;
            }
        }

        _visibleLines = visible;
        _projectedDisplayText = string.Join("\n", _visibleLines.Select(v => v.Text));
    }
}
