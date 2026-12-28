// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Collections;
using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using LeafStem.Core.Models;
using LeafStem.Core.Security;
using LeafStem.Engine.Processes;
using LeafStem.Engine.Python;
using LeafStem.Engine.Terminal;

namespace LeafStem.Engine.CodeIntel;

/// <summary>
/// Offline local code reformatting service (<c>Ctrl+Alt+L</c>) operating strictly on in-memory text
/// via stdin/stdout pipes or isolated temp buffers — NEVER modifying workspace source files directly on disk.
/// </summary>
public sealed class CodeFormatterService
{
    private readonly string? _tempFolder;

    /// <param name="tempFolder">Where "dotnet format" may work on a copy; without it C# is tidied without outside programs.</param>
    public CodeFormatterService(string? tempFolder = null) =>
        _tempFolder = tempFolder is null ? null : StemFiles.Given(tempFolder, nameof(tempFolder));

    public const string PythonBuiltInFallbackStatusMessage =
        "已套用內建輕量整理；安裝 ruff 或 black 可啟用完整格式化";

    private static readonly TimeSpan ExternalToolTimeout = TimeSpan.FromSeconds(4);

    /// <summary>
    /// Formats <paramref name="sourceCode"/> according to <paramref name="filePath"/> or <paramref name="languageExtensionOverride"/>.
    /// </summary>
    public async Task<CodeFormattingResult> FormatCodeAsync(
        string sourceCode,
        string? filePath,
        string? languageExtensionOverride = null,
        PythonEnvironmentInfo? pythonEnv = null,
        string? workspaceRoot = null,
        bool allowExternalPythonFormatters = true,
        CancellationToken cancellationToken = default)
    {
        string originalNormalized = (sourceCode ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal);
        string ext = ResolveExtension(filePath, languageExtensionOverride);
        if (string.IsNullOrWhiteSpace(workspaceRoot) && Path.IsPathFullyQualified(filePath ?? "")) workspaceRoot = Path.GetDirectoryName(filePath);
        if (string.IsNullOrWhiteSpace(originalNormalized))
        {
            return new CodeFormattingResult(
                Succeeded: true,
                FormattedText: string.Empty,
                ContentChanged: false,
                EngineUsed: "No-Op",
                StatusMessage: "目前內容為空，無需格式化");
        }

        return ext switch
        {
            ".json" => FormatJsonPureCSharp(originalNormalized),
            ".py" or ".pyw" => await FormatPythonAsync(
                originalNormalized,
                filePath, workspaceRoot,
                pythonEnv,
                allowExternalPythonFormatters,
                cancellationToken).ConfigureAwait(false),
            ".cs" => await FormatCSharpAsync(
                originalNormalized,
                filePath,
                workspaceRoot,
                cancellationToken).ConfigureAwait(false),
            ".m" => FormatMatlabPureCSharp(originalNormalized),
            ".js" or ".jsx" or ".ts" or ".tsx" or ".mjs" or ".go" or ".rs" or ".java" or ".c" or ".cpp" or ".h" or ".hpp" or ".css" =>
                FormatBraceLanguagePureCSharp(originalNormalized, ext),
            _ => FormatGenericWhitespacePureCSharp(originalNormalized, ext)
        };
    }

    // =========================================================================
    // 1. JSON Formatter (System.Text.Json, 2-space indent, CJK unescaped)
    // =========================================================================

    public static CodeFormattingResult FormatJsonPureCSharp(string sourceCode)
    {
        string original = (sourceCode ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal);
        try
        {
            using var doc = JsonDocument.Parse(original, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });

            var options = new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            };

            string formatted = JsonSerializer.Serialize(doc.RootElement, options)
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .TrimEnd('\n') + "\n";

            bool changed = !string.Equals(original, formatted, StringComparison.Ordinal);
            return new CodeFormattingResult(
                Succeeded: true,
                FormattedText: formatted,
                ContentChanged: changed,
                EngineUsed: "System.Text.Json (2-Space UTF-8)",
                StatusMessage: changed ? "已完成 JSON 格式化（保留中文字元不轉義）" : "JSON 排版已符合規範");
        }
        catch (JsonException ex)
        {
            long line = (ex.LineNumber ?? 0) + 1;
            return new CodeFormattingResult(
                Succeeded: false,
                FormattedText: original,
                ContentChanged: false,
                EngineUsed: "System.Text.Json",
                StatusMessage: $"JSON 語法錯誤（第 {line} 行）：無法格式化");
        }
    }

    // =========================================================================
    // 2. Python Formatter (ruff format -> black -> Pure C# PEP 8 Light Cleanup)
    // =========================================================================

    private static async Task<CodeFormattingResult> FormatPythonAsync(
        string original,
        string? filePath, string? workspaceRoot,
        PythonEnvironmentInfo? pythonEnv,
        bool allowExternalTools,
        CancellationToken cancellationToken)
    {
        if (allowExternalTools)
        {
            var envVars = BuildMergedPythonEnvironment(pythonEnv);
            envVars.TryGetValue("PATH", out string? mergedPath);
            string stdinFileName = !string.IsNullOrWhiteSpace(filePath) && !filePath.StartsWith("untitled:", StringComparison.OrdinalIgnoreCase)
                ? Path.GetFileName(filePath)
                : "script.py";

            // Probe 1: ruff format --stdin-filename <name> -
            string? ruffExe = FindToolExecutable("ruff", mergedPath, pythonEnv, workspaceRoot);
            if (!string.IsNullOrWhiteSpace(ruffExe))
            {
                var ruffOut = await TryRunStdinFormatterAsync(
                    ruffExe, workspaceRoot,
                    ["format", "--stdin-filename", stdinFileName, "-"],
                    original,
                    envVars,
                    pythonEnv?.RootDirectory,
                    cancellationToken).ConfigureAwait(false);

                if (ruffOut is not null)
                {
                    string normalizedOut = ruffOut.Replace("\r\n", "\n", StringComparison.Ordinal);
                    bool changed = !string.Equals(original, normalizedOut, StringComparison.Ordinal);
                    return new CodeFormattingResult(
                        Succeeded: true,
                        FormattedText: normalizedOut,
                        ContentChanged: changed,
                        EngineUsed: "ruff format",
                        StatusMessage: changed ? "已透過本機 ruff format 完成格式化" : "程式碼已符合 ruff format 規範");
                }
            }

            // Probe 2: black --quiet -
            string? blackExe = FindToolExecutable("black", mergedPath, pythonEnv, workspaceRoot);
            if (!string.IsNullOrWhiteSpace(blackExe))
            {
                var blackOut = await TryRunStdinFormatterAsync(
                    blackExe, workspaceRoot,
                    ["--quiet", "-"],
                    original,
                    envVars,
                    pythonEnv?.RootDirectory,
                    cancellationToken).ConfigureAwait(false);

                if (blackOut is not null)
                {
                    string normalizedOut = blackOut.Replace("\r\n", "\n", StringComparison.Ordinal);
                    bool changed = !string.Equals(original, normalizedOut, StringComparison.Ordinal);
                    return new CodeFormattingResult(
                        Succeeded: true,
                        FormattedText: normalizedOut,
                        ContentChanged: changed,
                        EngineUsed: "black",
                        StatusMessage: changed ? "已透過本機 black 完成格式化" : "程式碼已符合 black 規範");
                }
            }
        }

        // Fallback 3: Pure C# PEP 8 lightweight cleanup
        string cleaned = FormatPythonPep8LightPureCSharp(original);
        bool fallbackChanged = !string.Equals(original, cleaned, StringComparison.Ordinal);
        return new CodeFormattingResult(
            Succeeded: true,
            FormattedText: cleaned,
            ContentChanged: fallbackChanged,
            EngineUsed: "Leaf PEP 8 Light (Pure C#)",
            StatusMessage: PythonBuiltInFallbackStatusMessage,
            UsedFallbackFormatter: true);
    }

    /// <summary>
    /// Built-in pure C# PEP 8 lightweight cleanup:
    /// converts leading indentation tabs to 4 spaces (preserving multiline string bodies),
    /// trims trailing horizontal whitespace, collapses excessive blank lines, and ensures a single trailing newline.
    /// </summary>
    public static string FormatPythonPep8LightPureCSharp(string sourceCode)
    {
        string normalized = (sourceCode ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal);
        if (string.IsNullOrWhiteSpace(normalized)) return string.Empty;

        string[] lines = normalized.Split('\n');
        var outLines = new List<string>(lines.Length);
        bool inTripleDouble = false;
        bool inTripleSingle = false;
        int consecutiveBlanks = 0;

        for (int i = 0; i < lines.Length; i++)
        {
            string raw = lines[i];

            // Preserve multiline triple-quoted string bodies untouched!
            if (inTripleDouble || inTripleSingle)
            {
                outLines.Add(raw);
                string delim = inTripleDouble ? "\"\"\"" : "'''";
                if (CountUnescapedDelimiter(raw, delim) % 2 == 1)
                {
                    inTripleDouble = false;
                    inTripleSingle = false;
                }
                continue;
            }

            // Convert leading tabs to 4 spaces and trim trailing horizontal spaces/tabs
            string trimmedEnd = raw.TrimEnd(' ', '\t');
            if (trimmedEnd.Length == 0)
            {
                consecutiveBlanks++;
                // PEP 8 allows max 2 consecutive blank lines at top level, 1 inside indented blocks
                int maxBlanks = DetectNextNonEmptyIndent(lines, i + 1) > 0 ? 1 : 2;
                if (outLines.Count > 0 && consecutiveBlanks <= maxBlanks)
                {
                    outLines.Add(string.Empty);
                }
                continue;
            }

            // Ensure PEP 8 blank lines before top-level class/def if preceded by non-decorator code
            int currentIndent = ComputeLeadingIndentSpaces(trimmedEnd);
            string body = trimmedEnd.TrimStart(' ', '\t');
            if (currentIndent == 0 &&
                outLines.Count > 0 &&
                consecutiveBlanks == 0 &&
                (body.StartsWith("class ", StringComparison.Ordinal) ||
                 body.StartsWith("def ", StringComparison.Ordinal) ||
                 body.StartsWith("async def ", StringComparison.Ordinal)))
            {
                string prevNonEmpty = outLines[^1].TrimStart();
                if (!prevNonEmpty.StartsWith('@') && !prevNonEmpty.StartsWith('#'))
                {
                    outLines.Add(string.Empty);
                    outLines.Add(string.Empty);
                }
            }

            consecutiveBlanks = 0;
            string cleanLine = new string(' ', currentIndent) + ExpandCodeTabsOutsideStrings(body);
            outLines.Add(cleanLine);

            // Track opening triple quotes
            if (CountUnescapedDelimiter(cleanLine, "\"\"\"") % 2 == 1)
            {
                inTripleDouble = true;
            }
            else if (CountUnescapedDelimiter(cleanLine, "'''") % 2 == 1)
            {
                inTripleSingle = true;
            }
        }

        while (outLines.Count > 0 && outLines[^1].Length == 0)
        {
            outLines.RemoveAt(outLines.Count - 1);
        }

        return outLines.Count == 0 ? string.Empty : string.Join("\n", outLines) + "\n";
    }

    // =========================================================================
    // 3. C# Formatter (Isolated Temp Buffer dotnet format whitespace -> Pure C#)
    // =========================================================================

    private async Task<CodeFormattingResult> FormatCSharpAsync(
        string original,
        string? filePath,
        string? workspaceRoot,
        CancellationToken cancellationToken)
    {
        bool hasDotnetProject = HasDotnetProjectOrSolution(workspaceRoot, filePath);
        if (hasDotnetProject && _tempFolder is not null)
        {
            string? isolatedFormatted = await TryRunIsolatedDotnetFormatWhitespaceAsync(original, _tempFolder, workspaceRoot, cancellationToken).ConfigureAwait(false);
            if (isolatedFormatted is not null)
            {
                string normalizedOut = isolatedFormatted.Replace("\r\n", "\n", StringComparison.Ordinal);
                bool changed = !string.Equals(original, normalizedOut, StringComparison.Ordinal);
                return new CodeFormattingResult(
                    Succeeded: true,
                    FormattedText: normalizedOut,
                    ContentChanged: changed,
                    EngineUsed: "dotnet format (Isolated Buffer)",
                    StatusMessage: changed ? "已透過 dotnet format 完成 C# 格式化" : "C# 程式碼排版已符合規範");
            }
        }

        return FormatBraceLanguagePureCSharp(original, ".cs");
    }

    private static bool HasDotnetProjectOrSolution(string? workspaceRoot, string? filePath)
    {
        string? probeDir = !string.IsNullOrWhiteSpace(workspaceRoot) && Directory.Exists(workspaceRoot)
            ? workspaceRoot
            : (!string.IsNullOrWhiteSpace(filePath) && !filePath.StartsWith("untitled:", StringComparison.OrdinalIgnoreCase)
                ? Path.GetDirectoryName(filePath)
                : null);

        if (string.IsNullOrWhiteSpace(probeDir) || !Directory.Exists(probeDir))
        {
            return false;
        }

        try
        {
            string? cur = Path.GetFullPath(probeDir);
            for (int depth = 0; depth < 3 && !string.IsNullOrWhiteSpace(cur) && Directory.Exists(cur); depth++)
            {
                if (Directory.EnumerateFiles(cur, "*.csproj", SearchOption.TopDirectoryOnly).Any() ||
                    Directory.EnumerateFiles(cur, "*.slnx", SearchOption.TopDirectoryOnly).Any() ||
                    Directory.EnumerateFiles(cur, "*.sln", SearchOption.TopDirectoryOnly).Any())
                {
                    return true;
                }

                cur = Path.GetDirectoryName(cur);
            }
        }
        catch
        {
            // Ignore IO errors on parent traversal.
        }

        return false;
    }

    private static async Task<string?> TryRunIsolatedDotnetFormatWhitespaceAsync(
        string sourceCode,
        string tempFolder, string? workspaceRoot,
        CancellationToken externalToken)
    {
        string tempDir = Path.Combine(tempFolder, $"LeafStem_CsFmt_{Guid.NewGuid():N}");
        try
        {
            string tempFile = Path.Combine(tempDir, "Snippet.cs");
            StemFiles.Write(tempFolder, tempFile, sourceCode);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
            cts.CancelAfter(ExternalToolTimeout);

            var psi = new ProcessStartInfo
            {
                FileName = "dotnet",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = tempDir
            };
            psi.ArgumentList.Add("format");
            psi.ArgumentList.Add("whitespace");
            psi.ArgumentList.Add(tempDir);
            psi.ArgumentList.Add("--folder");
            psi.ArgumentList.Add("--verbosity");
            psi.ArgumentList.Add("quiet");
            psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
            psi.Environment["DOTNET_NOLOGO"] = "1";

            using var held = StemProcess.Start(psi, workspaceRoot);
            var proc = held.Process;

            _ = held.ReadToEnd(held.StandardOutput!, cts.Token);
            _ = held.ReadToEnd(held.StandardError!, cts.Token);
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);

            if (proc.ExitCode != 0 || !File.Exists(tempFile))
            {
                return null;
            }

            string formatted = await File.ReadAllTextAsync(tempFile, Encoding.UTF8, externalToken).ConfigureAwait(false);
            return formatted.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n') + "\n";
        }
        catch
        {
            return null;
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
            catch
            {
                // Ignore temp cleanup race.
            }
        }
    }

    // =========================================================================
    // 4. Pure C# Smart Brace & MATLAB Formatters
    // =========================================================================

    public static CodeFormattingResult FormatBraceLanguagePureCSharp(string sourceCode, string extension)
    {
        string original = (sourceCode ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal);
        string[] lines = original.Split('\n');
        var outLines = new List<string>(lines.Length);

        int indentSize = string.Equals(extension, ".js", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(extension, ".jsx", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(extension, ".ts", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(extension, ".tsx", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(extension, ".css", StringComparison.OrdinalIgnoreCase)
            ? 2
            : 4;

        int braceLevel = 0;
        bool inBlockComment = false;
        int consecutiveBlanks = 0;

        foreach (string rawLine in lines)
        {
            if (inBlockComment)
            {
                string trimmedComment = rawLine.TrimEnd(' ', '\t');
                outLines.Add(trimmedComment);
                if (trimmedComment.Contains("*/", StringComparison.Ordinal))
                {
                    inBlockComment = false;
                }
                continue;
            }

            string trimmed = rawLine.Trim();
            if (trimmed.Length == 0)
            {
                consecutiveBlanks++;
                if (outLines.Count > 0 && consecutiveBlanks <= 2)
                {
                    outLines.Add(string.Empty);
                }
                continue;
            }

            consecutiveBlanks = 0;
            var (leadingClosers, netDelta) = AnalyzeLineBraces(trimmed, ref inBlockComment);

            int effectiveLevel = Math.Max(0, braceLevel - leadingClosers);
            bool isCaseLabel = Regex.IsMatch(trimmed, @"^(case\b.+:|default\s*:)");
            if (isCaseLabel && effectiveLevel > 0)
            {
                effectiveLevel = Math.Max(0, effectiveLevel - 1);
            }

            string indent = new string(' ', effectiveLevel * indentSize);
            outLines.Add(indent + trimmed);

            braceLevel = Math.Max(0, braceLevel + netDelta);
        }

        while (outLines.Count > 0 && outLines[^1].Length == 0)
        {
            outLines.RemoveAt(outLines.Count - 1);
        }

        string formatted = outLines.Count == 0 ? string.Empty : string.Join("\n", outLines) + "\n";
        bool changed = !string.Equals(original, formatted, StringComparison.Ordinal);
        return new CodeFormattingResult(
            Succeeded: true,
            FormattedText: formatted,
            ContentChanged: changed,
            EngineUsed: $"Leaf Smart Formatter ({extension})",
            StatusMessage: changed ? $"已完成 {extension} 智慧縮排與排版整理" : "程式碼縮排與排版已符合規範");
    }

    public static CodeFormattingResult FormatMatlabPureCSharp(string sourceCode)
    {
        string original = (sourceCode ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal);
        string[] lines = original.Split('\n');
        var outLines = new List<string>(lines.Length);

        int depth = 0;
        int consecutiveBlanks = 0;

        foreach (string rawLine in lines)
        {
            string trimmed = rawLine.Trim();
            if (trimmed.Length == 0)
            {
                consecutiveBlanks++;
                if (outLines.Count > 0 && consecutiveBlanks <= 2)
                {
                    outLines.Add(string.Empty);
                }
                continue;
            }

            consecutiveBlanks = 0;

            if (trimmed.StartsWith("%%", StringComparison.Ordinal))
            {
                outLines.Add(trimmed);
                continue;
            }

            if (trimmed.StartsWith('%'))
            {
                outLines.Add(new string(' ', depth * 4) + trimmed);
                continue;
            }

            string codeHead = StripMatlabComment(trimmed).Trim();
            bool isMiddleKeyword = Regex.IsMatch(codeHead, @"^(elseif|else|case|otherwise|catch)\b");
            bool isEndKeyword = Regex.IsMatch(codeHead, @"^end\b");

            int lineDepth = depth;
            if (isEndKeyword || isMiddleKeyword)
            {
                lineDepth = Math.Max(0, depth - 1);
            }

            outLines.Add(new string(' ', lineDepth * 4) + trimmed);

            if (isEndKeyword)
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (Regex.IsMatch(codeHead, @"^(function|if|for|parfor|while|switch|try|classdef|properties|methods|events)\b") &&
                     !Regex.IsMatch(codeHead, @"\bend\s*;?\s*$"))
            {
                depth++;
            }
        }

        while (outLines.Count > 0 && outLines[^1].Length == 0)
        {
            outLines.RemoveAt(outLines.Count - 1);
        }

        string formatted = outLines.Count == 0 ? string.Empty : string.Join("\n", outLines) + "\n";
        bool changed = !string.Equals(original, formatted, StringComparison.Ordinal);
        return new CodeFormattingResult(
            Succeeded: true,
            FormattedText: formatted,
            ContentChanged: changed,
            EngineUsed: "Leaf MATLAB Formatter",
            StatusMessage: changed ? "已完成 MATLAB 智慧縮排與區段整理" : "MATLAB 程式碼排版已符合規範");
    }

    private static CodeFormattingResult FormatGenericWhitespacePureCSharp(string original, string ext)
    {
        string[] lines = original.Split('\n');
        var outLines = new List<string>(lines.Length);
        int blanks = 0;
        foreach (string line in lines)
        {
            string clean = line.TrimEnd(' ', '\t').Replace("\t", "    ", StringComparison.Ordinal);
            if (clean.Length == 0)
            {
                blanks++;
                if (outLines.Count > 0 && blanks <= 2) outLines.Add(string.Empty);
                continue;
            }
            blanks = 0;
            outLines.Add(clean);
        }

        while (outLines.Count > 0 && outLines[^1].Length == 0)
        {
            outLines.RemoveAt(outLines.Count - 1);
        }

        string formatted = outLines.Count == 0 ? string.Empty : string.Join("\n", outLines) + "\n";
        bool changed = !string.Equals(original, formatted, StringComparison.Ordinal);
        return new CodeFormattingResult(
            Succeeded: true,
            FormattedText: formatted,
            ContentChanged: changed,
            EngineUsed: $"Leaf Clean Formatter ({ext})",
            StatusMessage: changed ? "已完成縮排與行尾空白整理" : "檔案排版已符合規範");
    }

    // =========================================================================
    // Subprocess & Parsing Helpers
    // =========================================================================

    private static async Task<string?> TryRunStdinFormatterAsync(
        string executablePath, string? workspaceRoot,
        IReadOnlyList<string> args,
        string inputText,
        IReadOnlyDictionary<string, string> envVars,
        string? chosenRoot,
        CancellationToken externalToken)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
            cts.CancelAfter(ExternalToolTimeout);

            var psi = new ProcessStartInfo
            {
                FileName = executablePath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            foreach (string arg in args) psi.ArgumentList.Add(arg);
            foreach (var kv in envVars) psi.Environment[kv.Key] = kv.Value;

            using var held = StemProcess.Start(psi, workspaceRoot, chosenRoot);
            var proc = held.Process;

            await held.StandardInput!.WriteAsync(inputText.AsMemory(), cts.Token).ConfigureAwait(false);
            await held.StandardInput!.FlushAsync(cts.Token).ConfigureAwait(false);
            held.StandardInput!.Close();

            Task<string> outTask = held.ReadToEnd(held.StandardOutput!, cts.Token);
            Task<string> errTask = held.ReadToEnd(held.StandardError!, cts.Token);
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);

            string stdout = await outTask.ConfigureAwait(false);
            _ = await errTask.ConfigureAwait(false);

            if (proc.ExitCode != 0 || string.IsNullOrEmpty(stdout))
            {
                return null;
            }

            return stdout;
        }
        catch
        {
            return null;
        }
    }

    private static Dictionary<string, string> BuildMergedPythonEnvironment(PythonEnvironmentInfo? pythonEnv)
    {
        var baseEnv = PythonEnvironmentActivator.CurrentEnvironment();
        return pythonEnv is { IsValid: true } ? PythonEnvironmentActivator.BuildActivatedEnvironmentVariables(pythonEnv, baseEnv) : baseEnv;
    }

    internal static string? FindToolExecutable(string toolBaseName, string? mergedPath, PythonEnvironmentInfo? pythonEnv, string? workspaceRoot)
    {
        string[] exts = OperatingSystem.IsWindows() ? [".exe", ".cmd", ".bat"] : [""];
        var candidateDirs = new List<string>();

        if (pythonEnv is { IsValid: true })
        {
            candidateDirs.Add(Path.Combine(pythonEnv.RootDirectory, "Scripts"));
            candidateDirs.Add(Path.Combine(pythonEnv.RootDirectory, "bin"));
            candidateDirs.Add(pythonEnv.RootDirectory);
        }

        if (!string.IsNullOrWhiteSpace(mergedPath))
        {
            foreach (string dir in mergedPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string clean = dir.Trim('"');
                if (!LocalProcessRunnerService.IsWindowsAppsShimPath(clean))
                {
                    candidateDirs.Add(clean);
                }
            }
        }

        foreach (string dir in candidateDirs)
        {
            foreach (string ext in exts)
            {
                string full = Path.Combine(dir, toolBaseName + ext);
                if (!File.Exists(full)) continue;
                try { return StemProcess.Resolve(full, null, workspaceRoot, pythonEnv?.RootDirectory); }
                catch (Exception e) when (e is StemProcessException or IOException) { }          // in the workspace: look on
            }
        }

        return null;
    }

    private static (int LeadingClosers, int NetDelta) AnalyzeLineBraces(string trimmedLine, ref bool inBlockComment)
    {
        int leadingClosers = 0;
        bool seenNonCloser = false;
        int net = 0;

        int i = 0;
        while (i < trimmedLine.Length)
        {
            if (inBlockComment)
            {
                int endIdx = trimmedLine.IndexOf("*/", i, StringComparison.Ordinal);
                if (endIdx < 0) return (leadingClosers, net);
                inBlockComment = false;
                i = endIdx + 2;
                continue;
            }

            char c = trimmedLine[i];
            if (c == '/' && i + 1 < trimmedLine.Length)
            {
                if (trimmedLine[i + 1] == '/') break;
                if (trimmedLine[i + 1] == '*')
                {
                    inBlockComment = true;
                    i += 2;
                    continue;
                }
            }

            if (c is '"' or '\'' or '`')
            {
                seenNonCloser = true;
                char q = c;
                i++;
                while (i < trimmedLine.Length && trimmedLine[i] != q)
                {
                    if (trimmedLine[i] == '\\') i += 2;
                    else i++;
                }
                if (i < trimmedLine.Length) i++;
                continue;
            }

            if (c == '}')
            {
                if (!seenNonCloser) leadingClosers++;
                net--;
            }
            else if (c == '{')
            {
                seenNonCloser = true;
                net++;
            }
            else if (!char.IsWhiteSpace(c))
            {
                seenNonCloser = true;
            }

            i++;
        }

        return (leadingClosers, net);
    }

    private static string StripMatlabComment(string line)
    {
        bool inQuote = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '\'')
            {
                if (!inQuote && i > 0 && (char.IsLetterOrDigit(line[i - 1]) || line[i - 1] is ')' or ']' or '}'))
                {
                    continue; // Matrix transpose
                }
                inQuote = !inQuote;
            }
            else if (c == '%' && !inQuote)
            {
                return line[..i];
            }
        }

        return line;
    }

    private static int ComputeLeadingIndentSpaces(string line)
    {
        int spaces = 0;
        foreach (char c in line)
        {
            if (c == ' ') spaces++;
            else if (c == '\t') spaces += 4 - (spaces % 4);
            else break;
        }
        return spaces;
    }

    private static int DetectNextNonEmptyIndent(string[] lines, int startIdx)
    {
        for (int i = startIdx; i < lines.Length; i++)
        {
            string t = lines[i].TrimEnd(' ', '\t');
            if (t.Length > 0)
            {
                return ComputeLeadingIndentSpaces(t);
            }
        }
        return 0;
    }

    private static string ExpandCodeTabsOutsideStrings(string text)
    {
        if (!text.Contains('\t')) return text;
        var sb = new StringBuilder(text.Length + 8);
        bool inDouble = false;
        bool inSingle = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\\' && (inDouble || inSingle) && i + 1 < text.Length)
            {
                sb.Append(c);
                sb.Append(text[++i]);
                continue;
            }

            if (c == '"' && !inSingle) inDouble = !inDouble;
            else if (c == '\'' && !inDouble) inSingle = !inSingle;

            if (c == '\t' && !inDouble && !inSingle)
            {
                sb.Append("    ");
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    private static int CountUnescapedDelimiter(string line, string delim)
    {
        int count = 0;
        int idx = 0;
        while ((idx = line.IndexOf(delim, idx, StringComparison.Ordinal)) >= 0)
        {
            int backslashes = 0;
            for (int b = idx - 1; b >= 0 && line[b] == '\\'; b--) backslashes++;
            if (backslashes % 2 == 0) count++;
            idx += delim.Length;
        }
        return count;
    }

    private static string ResolveExtension(string? filePath, string? languageExtensionOverride)
    {
        if (!string.IsNullOrWhiteSpace(languageExtensionOverride))
        {
            return languageExtensionOverride.StartsWith('.')
                ? languageExtensionOverride.ToLowerInvariant()
                : "." + languageExtensionOverride.ToLowerInvariant();
        }

        if (!string.IsNullOrWhiteSpace(filePath) && !filePath.StartsWith("untitled:", StringComparison.OrdinalIgnoreCase))
        {
            string ext = Path.GetExtension(filePath);
            if (!string.IsNullOrWhiteSpace(ext)) return ext.ToLowerInvariant();
        }

        return ".py";
    }
}
