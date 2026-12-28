// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Collections;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using LeafStem.Core.Models;
using LeafStem.Core.Security;
using LeafStem.Engine.Processes;
using LeafStem.Engine.Python;

namespace LeafStem.Engine.Sandbox;

/// <summary>
/// Represents a single file patch proposed by an AI agent (either Unified Diff or full replacement content).
/// </summary>
public sealed record ShadowPatchFileEntry(
    string RelativePath,
    string? UnifiedDiff = null,
    string? FullReplacementContent = null);

/// <summary>
/// Input request for verifying an AI patch inside a completely isolated shadow sandbox.
/// </summary>
public sealed record ShadowPatchRequest(
    string WorkspaceRoot,
    IReadOnlyList<ShadowPatchFileEntry> Patches,
    string? VerificationCommandOverride = null,
    PythonEnvironmentInfo? ActivePythonEnvironment = null,
    int TimeoutSeconds = 90,
    string? ExplicitSandboxRoot = null);

public sealed record ShadowPatchFileResult(
    string RelativePath,
    bool AppliedSuccessfully,
    int AddedLines,
    int RemovedLines,
    string? ConflictMessage,
    string? OriginalContent,
    string? PatchedContent);

public sealed record ShadowPatchReport(
    bool PatchAppliedSuccessfully,
    bool TestsPassed,
    int ExitCode,
    string VerificationCommand,
    double ElapsedMs,
    string Stdout,
    string Stderr,
    bool UsedGitWorktree,
    string? SummaryNote,
    IReadOnlyList<ShadowPatchFileResult> FileResults,
    ShadowCheck Checked = ShadowCheck.NotRun);

/// <summary>S6.60: what was really checked. Only <see cref="Tests"/> can make <see cref="ShadowPatchReport.TestsPassed"/> true.</summary>
public enum ShadowCheck
{
    /// <summary>Nothing that says anything about the change: no tests were found, or none ran.</summary>
    NotRun,

    /// <summary>The changed Python files were only compiled.</summary>
    SyntaxOnly,

    /// <summary>Tests ran, or the command the person gave.</summary>
    Tests,
}

/// <summary>
/// Pure C# isolated Shadow Patch Sandbox for verifying AI-proposed diffs before any human-authorized write.
/// Copies the workspace to <c>(stem)\shadow_sandbox\&lt;guid&gt;\</c>,
/// applies unified diffs strictly inside the shadow copy, runs real project tests, and guarantees cleanup in <c>finally</c>.
/// Original workspace files are NEVER modified during verification.
/// </summary>
public sealed partial class ShadowPatchSandboxService
{
    private const long MaxCopiedFileBytes = 50L * 1024 * 1024;

    private static readonly HashSet<string> ExcludedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "bin", "obj", "node_modules", ".venv", "venv", "__pycache__", ".vs", ".idea", "dist", "build", "target"
    };

    [GeneratedRegex(@"^@@\s+-(?<oldStart>\d+)(?:,(?<oldCount>\d+))?\s+\+(?<newStart>\d+)(?:,(?<newCount>\d+))?\s+@@", RegexOptions.Compiled)]
    private static partial Regex HunkHeaderRegex();

    public async Task<ShadowPatchReport> VerifyPatchInSandboxAsync(
        ShadowPatchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.WorkspaceRoot) || !Directory.Exists(request.WorkspaceRoot))
        {
            throw new DirectoryNotFoundException($"Workspace directory not found: {request.WorkspaceRoot}");
        }

        string workspaceRoot = Path.GetFullPath(request.WorkspaceRoot);
        string sandboxBase = StemFiles.Given(request.ExplicitSandboxRoot, nameof(request.ExplicitSandboxRoot));
        if (StemFiles.Inside(sandboxBase, workspaceRoot) || StemFiles.Inside(StemFiles.RealPath(sandboxBase), StemFiles.RealPath(workspaceRoot))) throw new ArgumentException("The sandbox folder must not be in the workspace.", nameof(request));

        string shadowDir = Path.Combine(sandboxBase, Guid.NewGuid().ToString("N"));
        var sw = Stopwatch.StartNew();

        try
        {
            Directory.CreateDirectory(sandboxBase);

            // 1. A filtered copy of the workspace. S6.60: no "git worktree add" any more: it writes into the person's own
            //    repository (.git\worktrees) and starts the repository's post-checkout hook.
            Directory.CreateDirectory(shadowDir);
            var left = new List<string>();
            CopyDirectoryFiltered(workspaceRoot, shadowDir, left, cancellationToken);

            // 2. Apply patches strictly inside shadowDir
            var fileResults = new List<ShadowPatchFileResult>();
            bool allApplied = true;

            foreach (var patch in request.Patches)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string rel = NormalizeRelativePath(patch.RelativePath);
                string shadowTarget = Path.GetFullPath(Path.Combine(shadowDir, rel));

                // Path traversal guard: ensure target stays strictly inside shadowDir
                if (!StemFiles.Inside(shadowTarget, shadowDir))
                {
                    allApplied = false;
                    fileResults.Add(new ShadowPatchFileResult(rel, false, 0, 0, "拒絕套用：目標路徑超出沙盒工作區範圍。", null, null));
                    continue;
                }

                string originalText = File.Exists(shadowTarget)
                    ? await File.ReadAllTextAsync(shadowTarget, Encoding.UTF8, cancellationToken).ConfigureAwait(false)
                    : string.Empty;

                if (!string.IsNullOrEmpty(patch.UnifiedDiff))
                {
                    var applyRes = ApplyUnifiedDiff(originalText, patch.UnifiedDiff);
                    if (!applyRes.Success)
                    {
                        allApplied = false;
                        fileResults.Add(new ShadowPatchFileResult(rel, false, 0, 0, applyRes.ErrorMessage, originalText, null));
                        continue;
                    }

                    StemFiles.Write(shadowDir, shadowTarget, applyRes.PatchedText);

                    fileResults.Add(new ShadowPatchFileResult(
                        rel,
                        AppliedSuccessfully: true,
                        AddedLines: applyRes.AddedLines,
                        RemovedLines: applyRes.RemovedLines,
                        ConflictMessage: null,
                        OriginalContent: originalText,
                        PatchedContent: applyRes.PatchedText));
                }
                else if (patch.FullReplacementContent is not null)
                {
                    StemFiles.Write(shadowDir, shadowTarget, patch.FullReplacementContent);

                    int oldLines = string.IsNullOrEmpty(originalText) ? 0 : originalText.Split('\n').Length;
                    int newLines = string.IsNullOrEmpty(patch.FullReplacementContent) ? 0 : patch.FullReplacementContent.Split('\n').Length;
                    fileResults.Add(new ShadowPatchFileResult(
                        rel,
                        AppliedSuccessfully: true,
                        AddedLines: Math.Max(0, newLines - oldLines),
                        RemovedLines: Math.Max(0, oldLines - newLines),
                        ConflictMessage: null,
                        OriginalContent: originalText,
                        PatchedContent: patch.FullReplacementContent));
                }
                else
                {
                    allApplied = false;
                    fileResults.Add(new ShadowPatchFileResult(rel, false, 0, 0, "補丁內容為空。", originalText, null));
                }
            }

            if (!allApplied)
            {
                sw.Stop();
                return new ShadowPatchReport(
                    PatchAppliedSuccessfully: false,
                    TestsPassed: false,
                    ExitCode: -1,
                    VerificationCommand: string.Empty,
                    ElapsedMs: sw.Elapsed.TotalMilliseconds,
                    Stdout: string.Empty,
                    Stderr: string.Join("\n", fileResults.Where(r => !r.AppliedSuccessfully).Select(r => $"{r.RelativePath}: {r.ConflictMessage}")),
                    UsedGitWorktree: false,
                    SummaryNote: "補丁上下文衝突，已中止沙盒測試（真實專案原檔完全未受影響）。",
                    FileResults: fileResults);
            }

            // 3. Auto-detect or use override verification command
            string command = !string.IsNullOrWhiteSpace(request.VerificationCommandOverride)
                ? request.VerificationCommandOverride.Trim()
                : DetectVerificationCommand(shadowDir, request.Patches, request.ActivePythonEnvironment);
            if (command.Length == 0)
            {
                sw.Stop();
                return new ShadowPatchReport(true, false, -1, string.Empty, sw.Elapsed.TotalMilliseconds, string.Empty, string.Empty, false,
                    "補丁可以套用，但找不到能執行的測試，所以沒有驗證（NOT_RUN）。", fileResults);
            }

            // 4. Run verification command inside shadowDir with timeout & cancellation
            var (exitCode, stdout, stderr, timedOut) = await RunVerificationCommandAsync(
                shadowDir,
                command,
                request.ActivePythonEnvironment,
                Math.Max(5, request.TimeoutSeconds),
                cancellationToken).ConfigureAwait(false);

            sw.Stop();
            bool good = !timedOut && exitCode == 0;
            var kind = !string.IsNullOrWhiteSpace(request.VerificationCommandOverride) ? ShadowCheck.Tests
                : command.Contains(" -m py_compile ", StringComparison.Ordinal) ? ShadowCheck.SyntaxOnly
                : good && command.StartsWith("dotnet ", StringComparison.Ordinal) && !DotnetRanRegex().IsMatch(stdout) ? ShadowCheck.NotRun          // it ends with 0 without any tests
                : ShadowCheck.Tests;
            bool passed = good && kind == ShadowCheck.Tests;
            string note = good && kind == ShadowCheck.SyntaxOnly ? "只檢查了 Python 語法，沒有測試，所以不算測試通過。"
                : good && kind == ShadowCheck.NotRun ? "指令完成了，但沒有執行任何測試（NOT_RUN）。"
                : timedOut
                ? $"沙盒驗證逾時（>{request.TimeoutSeconds}s），已自動終止。"
                : (passed
                    ? $"沙盒實測通過 (Exit 0 · {sw.Elapsed.TotalSeconds:F1}s)，可由人類授權套用至真實工作區。"
                    : $"沙盒實測失敗 (Exit {exitCode} · {sw.Elapsed.TotalSeconds:F1}s)，真實專案原檔完全未受影響。");
            if (left.Count > 0) note += $" 有 {left.Count} 個項目太大、讀不到或是連結，沒有複製進沙盒，結果可能不同：{string.Join("、", left.Take(3))}";

            return new ShadowPatchReport(
                PatchAppliedSuccessfully: true,
                TestsPassed: passed,
                ExitCode: exitCode,
                VerificationCommand: command,
                ElapsedMs: sw.Elapsed.TotalMilliseconds,
                Stdout: stdout,
                Stderr: stderr,
                UsedGitWorktree: false,
                SummaryNote: note,
                FileResults: fileResults,
                Checked: kind);
        }
        finally
        {
            CleanupShadowWorkspace(shadowDir);
        }
    }

    [GeneratedRegex(@"\b(Passed|succeeded):\s*[1-9]", RegexOptions.IgnoreCase)]
    private static partial Regex DotnetRanRegex();

    /// <summary>The command that tests the project, or "" when there is nothing to run.</summary>
    public static string DetectVerificationCommand(
        string shadowDir,
        IReadOnlyList<ShadowPatchFileEntry> patches,
        PythonEnvironmentInfo? pythonEnv = null)
    {
        // 1. .NET solution or csproj
        var slnx = Directory.EnumerateFiles(shadowDir, "*.slnx", SearchOption.TopDirectoryOnly).FirstOrDefault()
                   ?? Directory.EnumerateFiles(shadowDir, "*.sln", SearchOption.TopDirectoryOnly).FirstOrDefault();
        if (slnx is not null)
        {
            return $"dotnet test \"{Path.GetFileName(slnx)}\"";
        }

        var csproj = Directory.EnumerateFiles(shadowDir, "*.csproj", SearchOption.AllDirectories).FirstOrDefault();
        if (csproj is not null)
        {
            return "dotnet test";
        }

        string pyExe = pythonEnv is { IsValid: true } && File.Exists(pythonEnv.PythonExecutablePath)
            ? (OperatingSystem.IsWindows() ? $"& \"{pythonEnv.PythonExecutablePath}\"" : $"\"{pythonEnv.PythonExecutablePath}\"")
            : "python";

        // 2. Python pytest / unittest project
        bool hasPytestConfig = File.Exists(Path.Combine(shadowDir, "pytest.ini")) ||
                               File.Exists(Path.Combine(shadowDir, "pyproject.toml"));
        bool hasTestPy = Directory.EnumerateFiles(shadowDir, "test_*.py", SearchOption.AllDirectories).Any() ||
                         Directory.EnumerateFiles(shadowDir, "*_test.py", SearchOption.AllDirectories).Any();

        if (hasPytestConfig)
        {
            return $"{pyExe} -m pytest";
        }

        if (hasTestPy)
        {
            return $"{pyExe} -m unittest discover -v";
        }

        // 3. Single Python script syntax + execution check
        var pyPatch = patches.FirstOrDefault(p => p.RelativePath.EndsWith(".py", StringComparison.OrdinalIgnoreCase));
        if (pyPatch is not null)
        {
            string rel = NormalizeRelativePath(pyPatch.RelativePath);
            return $"{pyExe} -m py_compile \"{rel}\"";
        }

        return string.Empty;
    }

    /// <summary>
    /// Pure C# Unified Diff applier with strict context verification and clear line-number conflict diagnostics.
    /// </summary>
    public static (bool Success, string PatchedText, int AddedLines, int RemovedLines, string? ErrorMessage) ApplyUnifiedDiff(
        string originalContent,
        string unifiedDiff)
    {
        bool useCrLf = originalContent.Contains("\r\n", StringComparison.Ordinal);
        string normOrig = originalContent.Replace("\r\n", "\n", StringComparison.Ordinal);
        var origLines = normOrig.Length == 0 ? new List<string>() : normOrig.Split('\n').ToList();
        bool origEndedWithNewline = normOrig.EndsWith('\n');
        if (origEndedWithNewline && origLines.Count > 0 && origLines[^1].Length == 0)
        {
            origLines.RemoveAt(origLines.Count - 1);
        }

        string[] diffLines = unifiedDiff.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var resultLines = new List<string>();
        int origCursor = 0;
        int addedCount = 0;
        int removedCount = 0;
        int hunkCount = 0;

        int i = 0;
        while (i < diffLines.Length)
        {
            string line = diffLines[i];
            var match = HunkHeaderRegex().Match(line);
            if (!match.Success)
            {
                i++;
                continue;
            }

            hunkCount++;
            int oldStart1 = int.Parse(match.Groups["oldStart"].Value);
            int targetOrigIdx = oldStart1 == 0 ? 0 : Math.Max(0, oldStart1 - 1);

            if (targetOrigIdx < origCursor)
            {
                return (false, string.Empty, 0, 0, $"Hunk #{hunkCount} 行號重疊（預期第 {oldStart1} 行，已處理至第 {origCursor + 1} 行）。");
            }

            if (targetOrigIdx > origLines.Count)
            {
                return (false, string.Empty, 0, 0, $"Hunk #{hunkCount} 起始行 {oldStart1} 超出原檔總行數 ({origLines.Count})。");
            }

            // Copy untouched lines prior to this hunk
            while (origCursor < targetOrigIdx)
            {
                resultLines.Add(origLines[origCursor]);
                origCursor++;
            }

            i++;
            while (i < diffLines.Length && !HunkHeaderRegex().IsMatch(diffLines[i]))
            {
                string hLine = diffLines[i];
                if (hLine.StartsWith("\\ No newline at end of file", StringComparison.Ordinal))
                {
                    i++;
                    continue;
                }

                if (hLine.StartsWith("--- ", StringComparison.Ordinal) || hLine.StartsWith("+++ ", StringComparison.Ordinal))
                {
                    break;
                }

                if (hLine.Length == 0)
                {
                    // Trailing empty line after final hunk
                    if (i == diffLines.Length - 1)
                    {
                        i++;
                        break;
                    }
                    // Blank context line without leading space
                    if (origCursor < origLines.Count && origLines[origCursor].Length == 0)
                    {
                        resultLines.Add(string.Empty);
                        origCursor++;
                        i++;
                        continue;
                    }
                    i++;
                    continue;
                }

                char prefix = hLine[0];
                string content = hLine.Length > 1 ? hLine[1..] : string.Empty;

                if (prefix == ' ')
                {
                    if (origCursor >= origLines.Count || !string.Equals(origLines[origCursor], content, StringComparison.Ordinal))
                    {
                        string actual = origCursor < origLines.Count ? origLines[origCursor] : "<EOF>";
                        return (false, string.Empty, 0, 0, $"Hunk #{hunkCount} 第 {origCursor + 1} 行上下文不符：預期 \"{content}\"，實際 \"{actual}\"。");
                    }
                    resultLines.Add(origLines[origCursor]);
                    origCursor++;
                }
                else if (prefix == '-')
                {
                    if (origCursor >= origLines.Count || !string.Equals(origLines[origCursor], content, StringComparison.Ordinal))
                    {
                        string actual = origCursor < origLines.Count ? origLines[origCursor] : "<EOF>";
                        return (false, string.Empty, 0, 0, $"Hunk #{hunkCount} 第 {origCursor + 1} 行刪除內容不符：預期 \"{content}\"，實際 \"{actual}\"。");
                    }
                    origCursor++;
                    removedCount++;
                }
                else if (prefix == '+')
                {
                    resultLines.Add(content);
                    addedCount++;
                }
                else
                {
                    break;
                }

                i++;
            }
        }

        if (hunkCount == 0)
        {
            return (false, string.Empty, 0, 0, "未偵測到有效的 Unified Diff 區段標頭（@@ -a,b +c,d @@）。");
        }

        while (origCursor < origLines.Count)
        {
            resultLines.Add(origLines[origCursor]);
            origCursor++;
        }

        string newline = useCrLf ? "\r\n" : "\n";
        string joined = string.Join(newline, resultLines);
        if (origEndedWithNewline || (resultLines.Count > 0 && normOrig.Length == 0))
        {
            joined += newline;
        }

        return (true, joined, addedCount, removedCount, null);
    }

    private static void CopyDirectoryFiltered(string sourceDir, string destDir, List<string> left, CancellationToken ct)
    {
        Directory.CreateDirectory(destDir);
        foreach (string file in Directory.EnumerateFiles(sourceDir))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var fi = new FileInfo(file);
                if (ExcludedDirectories.Contains(fi.Name)) continue;          // ".git" is a file in a Git worktree: it names the real repository
                if (fi.LinkTarget is not null || fi.Length > MaxCopiedFileBytes)
                {
                    left.Add(fi.Name);
                    continue;
                }
                string destFile = Path.Combine(destDir, fi.Name);
                File.Copy(file, destFile, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                left.Add(Path.GetFileName(file));          // in use or unreadable
            }
        }

        foreach (string subDir in Directory.EnumerateDirectories(sourceDir))
        {
            ct.ThrowIfCancellationRequested();
            string name = Path.GetFileName(subDir);
            if (ExcludedDirectories.Contains(name)) continue;
            if (new DirectoryInfo(subDir).LinkTarget is not null)          // a link may lead out of the workspace, or round in a circle
            {
                left.Add(name);
                continue;
            }
            CopyDirectoryFiltered(subDir, Path.Combine(destDir, name), left, ct);
        }
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr, bool TimedOut)> RunVerificationCommandAsync(
        string workingDirectory,
        string command,
        PythonEnvironmentInfo? pythonEnv,
        int timeoutSeconds,
        CancellationToken ct)
    {
        bool isWindows = OperatingSystem.IsWindows();
        string effectiveCmd = isWindows && command.TrimStart().StartsWith('"')
            ? "& " + command.TrimStart()
            : command;
        var psi = new ProcessStartInfo
        {
            FileName = isWindows ? "powershell.exe" : "/bin/sh",
            Arguments = isWindows
                ? $"-NoProfile -NonInteractive -Command \"{effectiveCmd.Replace("\"", "\\\"")}\""
                : $"-c \"{effectiveCmd.Replace("\"", "\\\"")}\"",
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        PythonEnvironmentActivator.Apply(psi, pythonEnv);

        psi.Environment["PYTHONUTF8"] = "1";
        psi.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";          // its summary is read
        psi.Environment["PYTHONIOENCODING"] = "utf-8";

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        StemProcess held;
        try { held = StemProcess.Start(psi, workingDirectory, chosenRoot: pythonEnv?.RootDirectory); }
        catch (StemProcessException e) { return (-1, string.Empty, e.Message, false); }
        using var _ = held;
        var stdoutSb = new StringBuilder();
        var stderrSb = new StringBuilder();

        try
        {
            await Task.WhenAll(Pump(held, held.StandardOutput!, stdoutSb, timeoutCts.Token), Pump(held, held.StandardError!, stderrSb, timeoutCts.Token),
                held.Process.WaitForExitAsync(timeoutCts.Token)).ConfigureAwait(false);
            return (held.Process.ExitCode, Text(stdoutSb), Text(stderrSb), false);
        }
        catch (StemProcessException e)
        {
            return (-1, Text(stdoutSb), e.Message, false);
        }
        catch (OperationCanceledException)
        {
            held.End();
            if (ct.IsCancellationRequested) throw;
            return (-1, Text(stdoutSb), Text(stderrSb), true);
        }
    }

    private static string Text(StringBuilder kept)
    {
        lock (kept) return kept.ToString().TrimEnd();
    }

    /// <summary>What was read stays when the time runs out.</summary>
    private static async Task Pump(StemProcess held, StreamReader reader, StringBuilder kept, CancellationToken cancel)
    {
        var buffer = new char[4096];
        while (await reader.ReadAsync(buffer.AsMemory(), cancel).ConfigureAwait(false) is > 0 and var n)
        {
            lock (kept)
            {
                if (kept.Length + n <= StemProcess.MaxOutput)
                {
                    kept.Append(buffer, 0, n);
                    continue;
                }
            }
            held.End();
            throw new StemProcessException("output-limit", "輸出太多，已停止程式：" + held.Name);
        }
    }

    private static void CleanupShadowWorkspace(string shadowDir)
    {
        try
        {
            if (!Directory.Exists(shadowDir)) return;
            // read-only files first; linked folders are not followed
            foreach (string file in Directory.EnumerateFiles(shadowDir, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                try { File.SetAttributes(file, FileAttributes.Normal); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            Directory.Delete(shadowDir, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static string NormalizeRelativePath(string path) =>
        path.Trim().Replace('\\', '/').TrimStart('/');
}
