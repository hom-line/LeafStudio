// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Diagnostics;
using System.Text;
using LeafStem.Engine.Processes;

namespace LeafStem.Engine.Git;

public sealed record GitFileChange(
    string RelativePath,
    string FullPath,
    string StatusCode,
    bool IsStaged,
    string? OldPath = null);          // S6.73: a rename's or copy's name before

public sealed record GitStatusSnapshot(
    bool IsGitRepository,
    string BranchName,
    string? UpstreamTracking,
    IReadOnlyList<GitFileChange> Changes,
    string? StatusNote = null);

public sealed record GitHeadDiffPair(
    string FullPath,
    string RelativePath,
    string HeadContent,
    string WorkingContent,
    string? Problem = null);          // S6.73: HEAD could not be read (not: the file is not in HEAD)

public enum GitLineDiffKind
{
    Added,
    Modified,
    Deleted
}

public sealed record GitLineDiffHunk(
    GitLineDiffKind Kind,
    int StartLine,
    int EndLine,
    int OldStartLine,
    int OldCount,
    int NewStartLine,
    int NewCount,
    IReadOnlyList<string> OriginalLines,
    IReadOnlyList<string> AddedLines,
    bool OldNoNewline = false,          // S6.73: 「\ No newline at end of file」 after the old side's last line
    bool NewNoNewline = false);

/// <summary>
/// Strictly local-only Git CLI wrapper (forbids remote network verbs such as push/pull/fetch/clone).
/// Read methods are safe for UI/AI context; Stage/Unstage/Commit are human-only UI operations.
/// </summary>
public sealed partial class LocalGitService
{
    private static readonly HashSet<string> ForbiddenNetworkSubcommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "push", "pull", "fetch", "clone", "remote", "ls-remote", "submodule"
    };

    private readonly TimeSpan _commandTimeout;

    public LocalGitService(TimeSpan? commandTimeout = null)
    {
        _commandTimeout = commandTimeout ?? TimeSpan.FromSeconds(10);
    }

    /// <summary>S6.73: the folder of the repository that <paramref name="folder"/> is in. Started false: git could not be started (or it is off).</summary>
    public async Task<(bool Started, string? TopLevel, string Said)> GetTopLevelAsync(string folder, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return (true, null, string.Empty);
        var res = await RunLocalGitAsync(folder, ["rev-parse", "--show-toplevel"], cancellationToken).ConfigureAwait(false);
        if (!res.Started) return (false, null, res.StdErr);
        string top = res.StdOut.Trim();
        if (res.ExitCode != 0 || top.Length == 0) return (true, null, res.StdErr.Trim());
        try { return (true, Path.GetFullPath(top), string.Empty); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return (true, null, string.Empty); }
    }

    public async Task<GitStatusSnapshot> GetStatusAsync(string workspaceRoot, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot) || !Directory.Exists(workspaceRoot))
        {
            return new GitStatusSnapshot(false, string.Empty, null, Array.Empty<GitFileChange>(), "尚未開啟工作區資料夾");
        }

        // S6.73: -z: names as they are (no quotes, no octal escapes for Chinese names)
        var res = await RunLocalGitAsync(workspaceRoot, ["status", "--porcelain=v1", "-b", "-z", "--untracked-files=all"], cancellationToken).ConfigureAwait(false);
        if (!res.Started)
        {
            return new GitStatusSnapshot(false, string.Empty, null, Array.Empty<GitFileChange>(), "本機未安裝 git 或無法啟動");
        }

        if (res.ExitCode != 0)
        {
            return new GitStatusSnapshot(false, string.Empty, null, Array.Empty<GitFileChange>(), "目前資料夾非 Git 儲存庫");
        }

        return ParsePorcelainV1StatusZ(workspaceRoot, res.StdOut);
    }

    /// <summary>
    /// Pure parser for `git status --porcelain=v1 -b` output (unit-testable without shelling out).
    /// </summary>
    public static GitStatusSnapshot ParsePorcelainV1Status(string workspaceRoot, string porcelainOutput)
    {
        string fullRoot = string.IsNullOrWhiteSpace(workspaceRoot) ? string.Empty : Path.GetFullPath(workspaceRoot);
        string branchName = "HEAD";
        string? upstream = null;
        var changes = new List<GitFileChange>();

        string normalized = (porcelainOutput ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal);
        foreach (string rawLine in normalized.Split('\n'))
        {
            if (string.IsNullOrEmpty(rawLine))
            {
                continue;
            }

            if (rawLine.StartsWith("## ", StringComparison.Ordinal))
            {
                string header = rawLine[3..].Trim();
                int dots = header.IndexOf("...", StringComparison.Ordinal);
                if (dots >= 0)
                {
                    branchName = header[..dots].Trim();
                    upstream = header[(dots + 3)..].Trim();
                }
                else
                {
                    branchName = header.Replace("No commits yet on ", string.Empty, StringComparison.Ordinal).Trim();
                }

                continue;
            }

            if (rawLine.Length < 4)
            {
                continue;
            }

            char indexCode = rawLine[0];
            char workTreeCode = rawLine[1];
            string rawPath = rawLine[3..].Trim().Trim('"');

            // Handle rename format: "old -> new"
            int arrow = rawPath.IndexOf(" -> ", StringComparison.Ordinal);
            string relPath = arrow >= 0 ? rawPath[(arrow + 4)..].Trim().Trim('"') : rawPath;
            string fullPath = string.IsNullOrEmpty(fullRoot)
                ? relPath
                : Path.GetFullPath(Path.Combine(fullRoot, relPath.Replace('/', Path.DirectorySeparatorChar)));

            if (indexCode == '?' && workTreeCode == '?')
            {
                changes.Add(new GitFileChange(relPath, fullPath, "??", IsStaged: false));
                continue;
            }

            if (indexCode != ' ' && indexCode != '?')
            {
                changes.Add(new GitFileChange(relPath, fullPath, indexCode.ToString(), IsStaged: true));
            }

            if (workTreeCode != ' ' && workTreeCode != '?')
            {
                changes.Add(new GitFileChange(relPath, fullPath, workTreeCode.ToString(), IsStaged: false));
            }
        }

        return new GitStatusSnapshot(true, branchName, upstream, changes);
    }

    public async Task<GitHeadDiffPair> GetFileHeadDiffAsync(string workspaceRoot, string relativePath, CancellationToken cancellationToken = default, string? headPath = null)
    {
        string gitPath = (headPath ?? relativePath).Replace('\\', '/');
        string fullPath = Path.GetFullPath(Path.Combine(workspaceRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)));

        // S6.73: is it in HEAD at all? Then reading it has to work; else it is an error, not an empty file
        var listed = await RunLocalGitAsync(workspaceRoot, ["ls-tree", "-z", "HEAD", "--", gitPath], cancellationToken).ConfigureAwait(false);
        bool inHead = listed.Started && listed.ExitCode == 0 && listed.StdOut.Length > 0;
        var headRes = inHead ? await RunLocalGitAsync(workspaceRoot, ["show", $"HEAD:{gitPath}"], cancellationToken).ConfigureAwait(false) : listed;
        string headContent = inHead && headRes.Started && headRes.ExitCode == 0 ? headRes.StdOut : string.Empty;
        // ls-tree fails only when HEAD cannot be read; no commit yet is no error
        bool noHead = listed.Started && listed.ExitCode != 0
            && (await RunLocalGitAsync(workspaceRoot, ["rev-parse", "--verify", "-q", "HEAD"], cancellationToken).ConfigureAwait(false)) is { Started: true, ExitCode: not 0 };
        string? problem = !listed.Started ? listed.StdErr : listed.ExitCode != 0 && !noHead ? (listed.StdErr.Length > 0 ? listed.StdErr : "git ls-tree") : inHead && (!headRes.Started || headRes.ExitCode != 0) ? (headRes.StdErr.Length > 0 ? headRes.StdErr : "git show") : null;
        string workingContent = File.Exists(fullPath)
            ? await File.ReadAllTextAsync(fullPath, Encoding.UTF8, cancellationToken).ConfigureAwait(false)
            : string.Empty;

        return new GitHeadDiffPair(fullPath, relativePath, headContent, workingContent, problem);
    }

    public async Task<string> GetStagedOrWorkingDiffSummaryAsync(string workspaceRoot, CancellationToken cancellationToken = default)
    {
        var staged = await RunLocalGitAsync(workspaceRoot, ["diff", "--cached", "--stat"], cancellationToken).ConfigureAwait(false);
        bool useCached = staged.Started && staged.ExitCode == 0 && !string.IsNullOrWhiteSpace(staged.StdOut);

        var statRes = useCached
            ? staged
            : await RunLocalGitAsync(workspaceRoot, ["diff", "--stat"], cancellationToken).ConfigureAwait(false);
        var patchRes = useCached
            ? await RunLocalGitAsync(workspaceRoot, ["diff", "--cached", "--unified=1"], cancellationToken).ConfigureAwait(false)
            : await RunLocalGitAsync(workspaceRoot, ["diff", "--unified=1"], cancellationToken).ConfigureAwait(false);

        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(statRes.StdOut))
        {
            sb.AppendLine(statRes.StdOut.Trim());
        }

        if (!string.IsNullOrWhiteSpace(patchRes.StdOut))
        {
            string patch = patchRes.StdOut.Length > 3000 ? patchRes.StdOut[..3000] + "\n..." : patchRes.StdOut;
            sb.AppendLine();
            sb.AppendLine(patch.Trim());
        }

        return sb.ToString().Trim();
    }

    public async Task<(bool Succeeded, string Output)> StageFileAsync(string workspaceRoot, string relativePath, CancellationToken cancellationToken = default)
    {
        var res = await RunLocalGitAsync(workspaceRoot, ["add", "--", relativePath], cancellationToken).ConfigureAwait(false);
        return (res.Started && res.ExitCode == 0, string.IsNullOrWhiteSpace(res.StdErr) ? res.StdOut : res.StdErr);
    }

    public async Task<(bool Succeeded, string Output)> UnstageFileAsync(string workspaceRoot, string relativePath, CancellationToken cancellationToken = default)
    {
        return await UnstageFileAsync(workspaceRoot, [relativePath], cancellationToken).ConfigureAwait(false);
    }

    /// <summary>S6.73: several names (a rename: both). Without any commit 「git rm --cached」 takes them out; any other failure is told as it is.</summary>
    public async Task<(bool Succeeded, string Output)> UnstageFileAsync(string workspaceRoot, IReadOnlyList<string> relativePaths, CancellationToken cancellationToken = default)
    {
        var head = await RunLocalGitAsync(workspaceRoot, ["rev-parse", "--verify", "-q", "HEAD"], cancellationToken).ConfigureAwait(false);
        if (!head.Started) return (false, head.StdErr);
        var res = head.ExitCode == 0
            ? await RunLocalGitAsync(workspaceRoot, ["reset", "-q", "HEAD", "--", .. relativePaths], cancellationToken).ConfigureAwait(false)
            : await RunLocalGitAsync(workspaceRoot, ["rm", "--cached", "-q", "--", .. relativePaths], cancellationToken).ConfigureAwait(false);
        return (res.Started && res.ExitCode == 0, string.IsNullOrWhiteSpace(res.StdErr) ? res.StdOut : res.StdErr);
    }

    public async Task<(bool Succeeded, string Output)> StageAllAsync(string workspaceRoot, CancellationToken cancellationToken = default)
    {
        var res = await RunLocalGitAsync(workspaceRoot, ["add", "-A"], cancellationToken).ConfigureAwait(false);
        return (res.Started && res.ExitCode == 0, string.IsNullOrWhiteSpace(res.StdErr) ? res.StdOut : res.StdErr);
    }

    /// <summary>S6.73: the tree of what is staged (the object id of the index's contents), or null. Writes only that tree's objects, as a commit would.</summary>
    public async Task<string?> GetIndexTreeAsync(string workspaceRoot, CancellationToken cancellationToken = default)
    {
        var res = await RunLocalGitAsync(workspaceRoot, ["write-tree"], cancellationToken).ConfigureAwait(false);
        return res.Started && res.ExitCode == 0 && res.StdOut.Trim().Length > 0 ? res.StdOut.Trim() : null;
    }

    /// <summary>S6.73: the tree of HEAD, or null.</summary>
    public async Task<string?> GetHeadTreeAsync(string workspaceRoot, CancellationToken cancellationToken = default)
    {
        var res = await RunLocalGitAsync(workspaceRoot, ["rev-parse", "--verify", "-q", "HEAD^{tree}"], cancellationToken).ConfigureAwait(false);
        return res.Started && res.ExitCode == 0 ? res.StdOut.Trim() : null;
    }

    public async Task<(bool Succeeded, string Output)> CommitAsync(string workspaceRoot, string message, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return (false, "Commit 訊息不可為空。");
        }

        var res = await RunLocalGitAsync(workspaceRoot, ["commit", "-m", message.Trim()], cancellationToken).ConfigureAwait(false);
        string text = !string.IsNullOrWhiteSpace(res.StdOut) ? res.StdOut.Trim() : res.StdErr.Trim();
        return (res.Started && res.ExitCode == 0, text);
    }

    public static (string TargetDirectory, IReadOnlyList<string> GitArgs) BuildWorktreeAddArgs(string workspaceRoot, string branchName)
    {
        string cleanRoot = Path.GetFullPath(workspaceRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string sanitizedBranch = new string(branchName.Trim().Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '/' ? c : '-').ToArray());
        if (string.IsNullOrWhiteSpace(sanitizedBranch))
        {
            sanitizedBranch = "leaf-wt-" + DateTime.Now.ToString("HHmmss");
        }

        string safeFolderSuffix = sanitizedBranch.Replace('/', '-');
        string parentDir = Path.GetDirectoryName(cleanRoot) ?? cleanRoot;
        string repoName = Path.GetFileName(cleanRoot);
        string targetDir = Path.Combine(parentDir, $"{repoName}-{safeFolderSuffix}");
        return (targetDir, ["worktree", "add", "-b", sanitizedBranch, targetDir]);
    }

    public async Task<IReadOnlyList<string>> ListWorktreesAsync(string workspaceRoot, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot) || !Directory.Exists(workspaceRoot))
            return Array.Empty<string>();

        var res = await RunLocalGitAsync(workspaceRoot, ["worktree", "list", "--porcelain"], cancellationToken).ConfigureAwait(false);
        if (!res.Started || res.ExitCode != 0) return Array.Empty<string>();

        var list = new List<string>();
        foreach (string line in res.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith("worktree ", StringComparison.OrdinalIgnoreCase))
            {
                list.Add(trimmed["worktree ".Length..].Trim());
            }
        }

        return list;
    }

    public async Task<(bool Succeeded, string TargetDirectory, string Output)> CreateWorktreeAsync(
        string workspaceRoot,
        string branchName,
        CancellationToken cancellationToken = default)
    {
        var (targetDir, args) = BuildWorktreeAddArgs(workspaceRoot, branchName);
        var res = await RunLocalGitAsync(workspaceRoot, args, cancellationToken).ConfigureAwait(false);
        string text = !string.IsNullOrWhiteSpace(res.StdOut) ? res.StdOut.Trim() : res.StdErr.Trim();
        return (res.Started && res.ExitCode == 0, targetDir, text);
    }

    /// <summary>
    /// Computes line-level working-tree diff hunks against HEAD/index using offline <c>git diff --unified=0 --no-color</c>.
    /// </summary>
    public async Task<IReadOnlyList<GitLineDiffHunk>> GetWorkingFileLineDiffAsync(
        string workspaceRoot,
        string filePath,
        CancellationToken cancellationToken = default,
        bool againstHead = false,
        string? renamedFrom = null)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot) ||
            string.IsNullOrWhiteSpace(filePath) ||
            !Directory.Exists(workspaceRoot) ||
            !File.Exists(filePath))
        {
            return Array.Empty<GitLineDiffHunk>();
        }

        string fullRoot = Path.GetFullPath(workspaceRoot);
        string fullFile = Path.GetFullPath(filePath);
        if (!fullFile.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
        {
            return Array.Empty<GitLineDiffHunk>();
        }

        string relPath = Path.GetRelativePath(fullRoot, fullFile).Replace('\\', '/');
        var res = await RunLocalGitAsync(
            fullRoot,
            againstHead
                ? renamedFrom is null ? ["diff", "--unified=0", "--inter-hunk-context=0", "--no-color", "HEAD", "--", relPath] : ["diff", "--unified=0", "--inter-hunk-context=0", "--no-color", "-M", "HEAD", "--", renamedFrom.Replace('\\', '/'), relPath]
                : ["diff", "--unified=0", "--no-color", "--", relPath],
            cancellationToken).ConfigureAwait(false);

        if (!res.Started || res.ExitCode != 0 || string.IsNullOrWhiteSpace(res.StdOut))
        {
            return Array.Empty<GitLineDiffHunk>();
        }

        // S6.73: blocks of one file only (a rename that git did not see as one would be two files' blocks)
        int files = 0;
        foreach (string line in res.StdOut.Split('\n')) if (line.StartsWith("diff --git ", StringComparison.Ordinal) && ++files > 1) return Array.Empty<GitLineDiffHunk>();
        return ParseUnifiedZeroDiff(res.StdOut);
    }

    private async Task<(bool Started, int ExitCode, string StdOut, string StdErr)> RunLocalGitAsync(
        string workspaceRoot,
        IReadOnlyList<string> args,
        CancellationToken cancellationToken)
    {
        if (args.Count > 0 && ForbiddenNetworkSubcommands.Contains(args[0]))
        {
            throw new InvalidOperationException($"離線安全護欄：禁止執行遠端網路 Git 指令 '{args[0]}'。");
        }

        var psi = new ProcessStartInfo
        {
            FileName = "git",
            WorkingDirectory = workspaceRoot,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        // S6.60: a repository's own settings must not start a program when it is only looked at, and nothing is left running behind
        // S6.73: names as they are (a Chinese name is not written as octal escapes)
        foreach (string arg in (string[])["-c", "core.fsmonitor=false", "-c", "gc.auto=0", "-c", "maintenance.auto=false", "-c", "core.quotePath=false", "-c", "protocol.allow=never", "-c", "fetch.recurseSubmodules=false", "-c", "submodule.recurse=false"])
        {
            psi.ArgumentList.Add(arg);
        }
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        // S6.73: a name is a name, never a pattern ([ab].txt is not a.txt); no other repository, index or work tree than this folder's
        psi.Environment["GIT_LITERAL_PATHSPECS"] = "1";
        foreach (string name in (string[])["GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_OBJECT_DIRECTORY", "GIT_ALTERNATE_OBJECT_DIRECTORIES", "GIT_COMMON_DIR", "GIT_NAMESPACE", "GIT_CEILING_DIRECTORIES", "GIT_DISCOVERY_ACROSS_FILESYSTEM", "GIT_CONFIG", "GIT_CONFIG_PARAMETERS", "GIT_CONFIG_COUNT", "GIT_EXTERNAL_DIFF", "GIT_EXEC_PATH"])
            psi.Environment.Remove(name);
        // S6.73: git itself does not go on the network: a partial clone does not fetch what it lacks; no transport is allowed (also for a git that a hook starts)
        psi.Environment["GIT_NO_LAZY_FETCH"] = "1";
        psi.Environment["GIT_ALLOW_PROTOCOL"] = "leaf-none";          // S6.73: looking does not lock the index (git in the 終端機 is not stopped by it)

        for (int i = 0; i < args.Count; i++)
        {
            psi.ArgumentList.Add(args[i]);
            if (i != 0 || args[0] is not ("diff" or "show")) continue;
            psi.ArgumentList.Add("--no-ext-diff");
            psi.ArgumentList.Add("--no-textconv");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_commandTimeout);

        try
        {
            timeoutCts.Token.ThrowIfCancellationRequested();          // S6.73: cancelled before it began (another folder, off): it does not begin
            using var held = StemProcess.Start(psi, workspaceRoot);
            var proc = held.Process;

            Task<string> outTask = held.ReadToEnd(held.StandardOutput!, timeoutCts.Token);
            Task<string> errTask = held.ReadToEnd(held.StandardError!, timeoutCts.Token);
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);

            string stdOut = await outTask.ConfigureAwait(false);
            string stdErr = await errTask.ConfigureAwait(false);
            return (true, proc.ExitCode, stdOut, stdErr);
        }
        catch (OperationCanceledException)
        {
            return (false, -1, string.Empty, "Git 指令逾時。");
        }
        catch (StemProcessException e) when (e.Code is "off" or "output-limit")
        {
            return (false, -1, string.Empty, e.Message);
        }
        catch
        {
            return (false, -1, string.Empty, "無法執行本機 git。");
        }
    }
}
