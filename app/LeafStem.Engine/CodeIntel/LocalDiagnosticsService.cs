// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Collections;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using LeafStem.Core.Models;
using LeafStem.Engine.Processes;
using LeafStem.Engine.Python;
using LeafStem.Engine.Terminal;

namespace LeafStem.Engine.CodeIntel;

public enum CodeDiagnosticSeverity
{
    Warning,
    Error,
    Information,
    Hint
}

public sealed record CodeDiagnosticItem(
    string FilePath,
    int Line,
    int Column,
    int Length,
    CodeDiagnosticSeverity Severity,
    string Code,
    string Message)
{
    public TerminalDiagnosticItem ToTerminalDiagnostic() => new(
        FilePath: FilePath,
        LineNumber: Line,
        Severity: Severity switch { CodeDiagnosticSeverity.Error => "error", CodeDiagnosticSeverity.Information => "info", CodeDiagnosticSeverity.Hint => "hint", _ => "warning" },
        Code: Code,
        Message: Message);
}

/// <summary>
/// 100% offline, read-only background static diagnostics service:
/// - Python: calls active Python <c>ast.parse()</c> via stdin/stdout JSON (2s timeout, zero file lock)
///   plus pure-C# mixed Tab/Space indentation warnings.
/// - JSON: <c>JsonDocument.Parse</c> exact syntax error line &amp; column.
/// - All code languages: whole-file balanced bracket verification skipping strings &amp; comments.
/// </summary>
public sealed class LocalDiagnosticsService
{
    private static readonly TimeSpan PythonSyntaxTimeout = TimeSpan.FromSeconds(2);

    private const string PythonSyntaxCheckScript = """
import ast
import json
import sys

src = sys.stdin.buffer.read().decode("utf-8", errors="replace")
try:
    ast.parse(src)
    resp = {"ok": True}
except SyntaxError as exc:
    resp = {
        "ok": False,
        "code": type(exc).__name__,
        "line": exc.lineno or 1,
        "column": exc.offset or 1,
        "endColumn": getattr(exc, "end_offset", None) or ((exc.offset or 1) + 4),
        "message": exc.msg or str(exc)
    }
sys.stdout.buffer.write(json.dumps(resp, ensure_ascii=False).encode("utf-8"))
""";

    public async Task<IReadOnlyList<CodeDiagnosticItem>> AnalyzeAsync(
        string filePath,
        string? sourceCode,
        string? languageExtension,
        PythonEnvironmentInfo? pythonEnv = null,
        CancellationToken cancellationToken = default)
    {
        var diagnostics = new List<CodeDiagnosticItem>();
        if (string.IsNullOrWhiteSpace(sourceCode))
        {
            return diagnostics;
        }

        string normalized = sourceCode.Replace("\r\n", "\n", StringComparison.Ordinal);
        string ext = ResolveExt(filePath, languageExtension);

        if (ext is ".py" or ".pyw")
        {
            if (pythonEnv is { IsValid: true } && File.Exists(pythonEnv.PythonExecutablePath))
            {
                var pyDiag = await CheckPythonSyntaxWithAstAsync(filePath, normalized, pythonEnv, cancellationToken).ConfigureAwait(false);
                if (pyDiag is not null)
                {
                    diagnostics.Add(pyDiag);
                }
            }

            diagnostics.AddRange(CheckMixedTabSpaceIndentation(filePath, normalized));
        }
        else if (ext == ".json")
        {
            var jsonDiag = CheckJsonSyntax(filePath, normalized);
            if (jsonDiag is not null)
            {
                diagnostics.Add(jsonDiag);
            }
        }

        // Whole-file balanced bracket check for non-plain languages (avoid duplicating Python SyntaxError if already reported)
        if (ext is not (".txt" or ".md") && !diagnostics.Any(d => d.Severity == CodeDiagnosticSeverity.Error))
        {
            var bracketDiag = CheckWholeFileBracketBalance(filePath, normalized, ext);
            if (bracketDiag is not null)
            {
                diagnostics.Add(bracketDiag);
            }
        }

        return diagnostics;
    }

    private static async Task<CodeDiagnosticItem?> CheckPythonSyntaxWithAstAsync(
        string filePath,
        string sourceCode,
        PythonEnvironmentInfo pythonEnv,
        CancellationToken externalToken)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
            cts.CancelAfter(PythonSyntaxTimeout);

            var psi = new ProcessStartInfo
            {
                FileName = pythonEnv.PythonExecutablePath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add("-I");          // S6.75: no ast.py of the project's folder, no PYTHON* settings
            psi.ArgumentList.Add("-B");
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(PythonSyntaxCheckScript);

            PythonEnvironmentActivator.Apply(psi, pythonEnv);

            using var held = StemProcess.Start(psi, chosenRoot: pythonEnv.RootDirectory);
            var proc = held.Process;

            await held.StandardInput!.WriteAsync(sourceCode.AsMemory(), cts.Token).ConfigureAwait(false);
            await held.StandardInput!.FlushAsync(cts.Token).ConfigureAwait(false);
            held.StandardInput!.Close();

            Task<string> outTask = held.ReadToEnd(held.StandardOutput!, cts.Token);
            Task<string> errTask = held.ReadToEnd(held.StandardError!, cts.Token);
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);

            string stdout = await outTask.ConfigureAwait(false);
            _ = await errTask.ConfigureAwait(false);
            if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout)) return null;

            using var doc = JsonDocument.Parse(stdout);
            var root = doc.RootElement;
            if (root.TryGetProperty("ok", out var okEl) && okEl.GetBoolean())
            {
                return null;
            }

            int line = root.TryGetProperty("line", out var ln) ? Math.Max(1, ln.GetInt32()) : 1;
            int col = root.TryGetProperty("column", out var c) ? Math.Max(1, c.GetInt32()) : 1;
            int endCol = root.TryGetProperty("endColumn", out var ec) ? Math.Max(col + 1, ec.GetInt32()) : col + 4;
            string code = root.TryGetProperty("code", out var cd) ? (cd.GetString() ?? "SyntaxError") : "SyntaxError";
            string msg = root.TryGetProperty("message", out var mg) ? (mg.GetString() ?? "Python 語法錯誤") : "Python 語法錯誤";

            return new CodeDiagnosticItem(
                FilePath: filePath,
                Line: line,
                Column: col,
                Length: Math.Max(1, endCol - col),
                Severity: CodeDiagnosticSeverity.Error,
                Code: code,
                Message: msg);
        }
        catch
        {
            return null;
        }
    }

    public static CodeDiagnosticItem? CheckJsonSyntax(string filePath, string sourceCode)
    {
        try
        {
            using var _ = JsonDocument.Parse(sourceCode, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow
            });
            return null;
        }
        catch (JsonException ex)
        {
            int line = (int)((ex.LineNumber ?? 0) + 1);
            int col = Utf16Column(sourceCode, line, ex.BytePositionInLine ?? 0) + 1;          // S6.75 (codex675 #18): the reader counts UTF-8 bytes
            return new CodeDiagnosticItem(
                FilePath: filePath,
                Line: Math.Max(1, line),
                Column: Math.Max(1, col),
                Length: 4,
                Severity: CodeDiagnosticSeverity.Error,
                Code: "JSON001",
                Message: ex.Message);
        }
    }

    private static IEnumerable<CodeDiagnosticItem> CheckMixedTabSpaceIndentation(string filePath, string sourceCode)
    {
        string[] lines = sourceCode.Split('\n');
        bool sawSpaceIndent = false;
        bool sawTabIndent = false;
        int firstTabLine = -1;

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (string.IsNullOrWhiteSpace(line)) continue;

            bool hasLeadSpace = false;
            bool hasLeadTab = false;
            foreach (char c in line)
            {
                if (c == ' ') hasLeadSpace = true;
                else if (c == '\t') hasLeadTab = true;
                else break;
            }

            if (hasLeadSpace && hasLeadTab)
            {
                yield return new CodeDiagnosticItem(
                    filePath, i + 1, 1, 4, CodeDiagnosticSeverity.Warning, "PYW001",
                    "同一行混用 Tab 與空白縮排（建議按 Ctrl+Alt+L 統一轉為 4 空白）");
                yield break;
            }

            if (hasLeadSpace) sawSpaceIndent = true;
            if (hasLeadTab)
            {
                sawTabIndent = true;
                if (firstTabLine < 0) firstTabLine = i + 1;
            }
        }

        if (sawSpaceIndent && sawTabIndent && firstTabLine > 0)
        {
            yield return new CodeDiagnosticItem(
                filePath, firstTabLine, 1, 4, CodeDiagnosticSeverity.Warning, "PYW001",
                "檔案同時混用 Tab 與空白縮排（建議按 Ctrl+Alt+L 統一為 4 空白）");
        }
    }

    public static CodeDiagnosticItem? CheckWholeFileBracketBalance(string filePath, string sourceCode, string ext)
    {
        bool isPython = ext is ".py" or ".pyw";
        bool isMatlab = ext == ".m";
        var stack = new Stack<(char Ch, int Line, int Col)>();          // S6.75: Line and Col are found again from the place (At), past comments and strings
        int line = 1;
        int col = 1;
        int n = sourceCode.Length;
        int i = 0;

        while (i < n)
        {
            char c = sourceCode[i];
            if (c == '\n') { line++; col = 1; i++; continue; }

            if (isPython && c == '#')
            {
                while (i < n && sourceCode[i] != '\n') i++;
                continue;
            }

            if (isMatlab && c == '%')
            {
                while (i < n && sourceCode[i] != '\n') i++;
                continue;
            }

            if (!isPython && !isMatlab && c == '/' && i + 1 < n)
            {
                if (sourceCode[i + 1] == '/') { while (i < n && sourceCode[i] != '\n') i++; continue; }
                if (sourceCode[i + 1] == '*')
                {
                    i += 2;
                    while (i + 1 < n && !(sourceCode[i] == '*' && sourceCode[i + 1] == '/'))
                    {
                        if (sourceCode[i] == '\n') { line++; col = 1; }
                        i++;
                    }
                    i += 2;
                    continue;
                }
            }

            if (c is '"' or '\'' or '`')
            {
                if (isMatlab && c == '\'' && i > 0 && (char.IsLetterOrDigit(sourceCode[i - 1]) || sourceCode[i - 1] is '_' or ')' or ']' or '}'))
                {
                    i++; col++; continue;
                }

                if (isPython && i + 2 < n && sourceCode[i + 1] == c && sourceCode[i + 2] == c)
                {
                    char q3 = c;
                    i += 3; col += 3;
                    while (i + 2 < n && !(sourceCode[i] == q3 && sourceCode[i + 1] == q3 && sourceCode[i + 2] == q3))
                    {
                        if (sourceCode[i] == '\n') { line++; col = 1; }
                        else col++;
                        i++;
                    }
                    i += 3;
                    continue;
                }

                char q = c;
                i++; col++;
                while (i < n && sourceCode[i] != q && sourceCode[i] != '\n')
                {
                    if (sourceCode[i] == '\\') { i += 2; col += 2; }
                    else { i++; col++; }
                }
                if (i < n && sourceCode[i] == q) { i++; col++; }
                continue;
            }

            if (c is '(' or '[' or '{')
            {
                stack.Push((c, 0, i));
            }
            else if (c is ')' or ']' or '}')
            {
                char expected = c switch { ')' => '(', ']' => '[', _ => '{' };
                if (stack.Count == 0 || stack.Peek().Ch != expected)
                {
                    var (atLine, atCol) = At(sourceCode, i);
                    return new CodeDiagnosticItem(filePath, atLine, atCol, 1, CodeDiagnosticSeverity.Error, "BRK001", $"多餘或未配對的右括號 '{c}'");
                }
                stack.Pop();
            }

            i++;
            col++;
        }

        if (stack.Count > 0)
        {
            var unclosed = stack.Pop();
            var (atLine, atCol) = At(sourceCode, unclosed.Col);
            return new CodeDiagnosticItem(filePath, atLine, atCol, 1, CodeDiagnosticSeverity.Error, "BRK001", $"括號 '{unclosed.Ch}' 未閉合");
        }

        return null;
    }

    /// <summary>1-based line and column (UTF-16) of a place in the text.</summary>
    internal static (int Line, int Column) At(string text, int index)
    {
        int line = 1, start = 0;
        for (int k = 0; k < index && k < text.Length; k++)
            if (text[k] == '\n') (line, start) = (line + 1, k + 1);
        return (line, index - start + 1);
    }

    /// <summary>0-based UTF-16 column of a UTF-8 byte count in a 1-based line.</summary>
    internal static int Utf16Column(string text, int line, long bytes)
    {
        int start = 0;
        for (int n = 1; n < line && start < text.Length; n++)
        {
            int end = text.IndexOf('\n', start);
            if (end < 0) return 0;
            start = end + 1;
        }
        long used = 0;
        int at = start;
        while (at < text.Length && text[at] != '\n' && used < bytes)
        {
            bool pair = char.IsSurrogatePair(text, at);
            used += pair ? 4 : text[at] < 0x80 ? 1 : text[at] < 0x800 ? 2 : 3;
            at += pair ? 2 : 1;
        }
        return at - start;
    }

    private static string ResolveExt(string? filePath, string? extOverride)
    {
        if (!string.IsNullOrWhiteSpace(extOverride))
        {
            return extOverride.StartsWith('.') ? extOverride.ToLowerInvariant() : "." + extOverride.ToLowerInvariant();
        }

        if (!string.IsNullOrWhiteSpace(filePath) && !filePath.StartsWith("untitled:", StringComparison.OrdinalIgnoreCase))
        {
            string ext = Path.GetExtension(filePath);
            if (!string.IsNullOrWhiteSpace(ext)) return ext.ToLowerInvariant();
        }

        return ".txt";
    }
}
