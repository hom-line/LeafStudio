// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Text;
using LeafStem.Core.Security;

namespace LeafStem.Engine.CodeIntel;

public sealed record CodeCellBlock(
    int CellIndex,
    string Title,
    int StartLine,
    int EndLine,
    int HeaderLine,
    string LanguageId);

public sealed record CellExecutionPayload(
    string Kind,
    string DisplayLabel,
    string Code,
    int StartLine,
    int EndLine,
    string TempScriptPath);

/// <summary>
/// Pure C# parser for scientific notebook-style code cells (<c># %%</c> in Python, <c>%%</c> in MATLAB)
/// and read-only temporary snippet materialization under <c>(stem)\temp_run\</c>.
/// </summary>
public static class CodeCellParser
{
    public static bool SupportsCells(string? languageId)
    {
        string lang = (languageId ?? string.Empty).Trim().ToLowerInvariant();
        return lang is "python" or "py" or "matlab" or "m";
    }

    public static IReadOnlyList<CodeCellBlock> ParseCells(string sourceText, string languageId)
    {
        if (string.IsNullOrEmpty(sourceText)) return Array.Empty<CodeCellBlock>();

        string lang = (languageId ?? string.Empty).Trim().ToLowerInvariant();
        bool isPython = lang is "python" or "py";
        bool isMatlab = lang is "matlab" or "m";
        if (!isPython && !isMatlab) return Array.Empty<CodeCellBlock>();

        string[] lines = sourceText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var headers = new List<(int LineNumber, string Title)>();

        for (int i = 0; i < lines.Length; i++)
        {
            string trimmed = lines[i].TrimStart();
            if (isPython && TryParsePythonCellHeader(trimmed, out string pyTitle))
            {
                headers.Add((i + 1, pyTitle));
            }
            else if (isMatlab && TryParseMatlabCellHeader(trimmed, out string mTitle))
            {
                headers.Add((i + 1, mTitle));
            }
        }

        if (headers.Count == 0) return Array.Empty<CodeCellBlock>();

        var cells = new List<CodeCellBlock>(headers.Count);
        for (int i = 0; i < headers.Count; i++)
        {
            int startLine = headers[i].LineNumber;
            int endLine = i + 1 < headers.Count ? headers[i + 1].LineNumber - 1 : lines.Length;
            string title = string.IsNullOrWhiteSpace(headers[i].Title)
                ? $"Cell {i + 1}"
                : headers[i].Title;

            cells.Add(new CodeCellBlock(
                CellIndex: i + 1,
                Title: title,
                StartLine: startLine,
                EndLine: Math.Max(startLine, endLine),
                HeaderLine: startLine,
                LanguageId: isPython ? "python" : "matlab"));
        }

        return cells;
    }

    public static CodeCellBlock? FindCellAtLine(IReadOnlyList<CodeCellBlock> cells, int logicalLineNumber)
    {
        if (cells is null || cells.Count == 0 || logicalLineNumber < 1) return null;
        foreach (var cell in cells)
        {
            if (logicalLineNumber >= cell.StartLine && logicalLineNumber <= cell.EndLine)
            {
                return cell;
            }
        }
        return null;
    }

    public static string ExtractCellCode(string sourceText, CodeCellBlock cell)
    {
        if (string.IsNullOrEmpty(sourceText) || cell is null) return string.Empty;
        string[] lines = sourceText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        int startIdx = Math.Clamp(cell.StartLine - 1, 0, Math.Max(0, lines.Length - 1));
        int endIdx = Math.Clamp(cell.EndLine - 1, startIdx, Math.Max(0, lines.Length - 1));

        var sb = new StringBuilder();
        for (int i = startIdx; i <= endIdx; i++)
        {
            sb.AppendLine(lines[i]);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Extracts the code snippet to execute (Selection > enclosing # %% Cell > current cursor line)
    /// and writes it to an isolated temp script under <c>(stem)\temp_run\</c>.
    /// Never modifies the original source file.
    /// </summary>
    public static CellExecutionPayload PrepareExecutionSnippet(
        string sourceText,
        string languageId,
        string? selectedText,
        int caretLogicalLine,
        string? sourceFilePath = null,
        string? tempRunDirectory = null)
    {
        string lang = (languageId ?? string.Empty).Trim().ToLowerInvariant();
        string normalizedSource = (sourceText ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal);
        string[] lines = normalizedSource.Split('\n');
        int safeLine = Math.Clamp(caretLogicalLine, 1, Math.Max(1, lines.Length));

        string kind;
        string displayLabel;
        string code;
        int startLine;
        int endLine;

        if (!string.IsNullOrWhiteSpace(selectedText))
        {
            kind = "Selection";
            code = selectedText.Replace("\r\n", "\n", StringComparison.Ordinal);
            int lineCount = code.Split('\n').Length;
            displayLabel = $"選取區段 ({lineCount} 行)";
            startLine = safeLine;
            endLine = safeLine + Math.Max(0, lineCount - 1);
        }
        else
        {
            var cells = ParseCells(normalizedSource, lang);
            var cell = FindCellAtLine(cells, safeLine);
            if (cell is not null)
            {
                kind = "Cell";
                code = ExtractCellCode(normalizedSource, cell);
                displayLabel = $"Cell #{cell.CellIndex}: {cell.Title} (L{cell.StartLine}-L{cell.EndLine})";
                startLine = cell.StartLine;
                endLine = cell.EndLine;
            }
            else
            {
                kind = "Line";
                code = lines.Length > 0 ? lines[safeLine - 1] : string.Empty;
                displayLabel = $"第 {safeLine} 行";
                startLine = safeLine;
                endLine = safeLine;
            }
        }

        string runDir = StemFiles.Given(tempRunDirectory, nameof(tempRunDirectory));

        string ext = lang is "matlab" or "m" ? ".m" : ".py";
        string stem = string.IsNullOrWhiteSpace(sourceFilePath)
            ? "scratch"
            : SanitizeFileStem(Path.GetFileNameWithoutExtension(sourceFilePath));
        string fileName = $"leaf_{stem}_{DateTime.Now:HHmmss}_{Guid.NewGuid():N}"[..Math.Min(48, $"leaf_{stem}_{DateTime.Now:HHmmss}_{Guid.NewGuid():N}".Length)] + ext;
        string tempPath = Path.Combine(runDir, fileName);

        // Preserve source directory in sys.path for Python snippets so relative imports still resolve.
        var fileContent = new StringBuilder();
        if (ext == ".py" && !string.IsNullOrWhiteSpace(sourceFilePath))
        {
            string? srcDir = Path.GetDirectoryName(sourceFilePath);
            if (!string.IsNullOrWhiteSpace(srcDir) && Directory.Exists(srcDir))
            {
                string escapedDir = srcDir.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal);
                fileContent.AppendLine("import sys as _leaf_sys");
                fileContent.AppendLine($"if '{escapedDir}' not in _leaf_sys.path: _leaf_sys.path.insert(0, '{escapedDir}')");
                fileContent.AppendLine("del _leaf_sys");
            }
        }
        fileContent.Append(code);
        if (!code.EndsWith('\n')) fileContent.AppendLine();

        StemFiles.Write(runDir, tempPath, fileContent.ToString());

        return new CellExecutionPayload(kind, displayLabel, code, startLine, endLine, tempPath);
    }

    public static string BuildExecutionCommand(
        CellExecutionPayload payload,
        string languageId,
        string? pythonExecutablePath)
    {
        string lang = (languageId ?? string.Empty).Trim().ToLowerInvariant();
        if (lang is "matlab" or "m")
        {
            string escaped = payload.TempScriptPath.Replace("'", "''", StringComparison.Ordinal);
            return $"matlab -batch \"run('{escaped}')\"";
        }

        string pyExe = string.IsNullOrWhiteSpace(pythonExecutablePath) ? "python" : pythonExecutablePath;
        return $"& \"{pyExe}\" -u \"{payload.TempScriptPath}\"";
    }

    private static bool TryParsePythonCellHeader(string trimmedStartLine, out string title)
    {
        title = string.Empty;
        if (trimmedStartLine.StartsWith("# %%", StringComparison.Ordinal))
        {
            title = trimmedStartLine[4..].Trim();
            return true;
        }
        if (trimmedStartLine.StartsWith("#%%", StringComparison.Ordinal))
        {
            title = trimmedStartLine[3..].Trim();
            return true;
        }
        return false;
    }

    private static bool TryParseMatlabCellHeader(string trimmedStartLine, out string title)
    {
        title = string.Empty;
        if (!trimmedStartLine.StartsWith("%%", StringComparison.Ordinal)) return false;
        if (trimmedStartLine.StartsWith("%%%", StringComparison.Ordinal)) return false;
        if (trimmedStartLine.Length > 2 && !char.IsWhiteSpace(trimmedStartLine[2])) return false;

        title = trimmedStartLine[2..].Trim();
        return true;
    }

    private static string SanitizeFileStem(string stem)
    {
        var sb = new StringBuilder();
        foreach (char c in stem)
        {
            if (char.IsLetterOrDigit(c) || c == '_' || c == '-')
            {
                sb.Append(c);
            }
            if (sb.Length >= 18) break;
        }
        return sb.Length > 0 ? sb.ToString() : "cell";
    }
}
