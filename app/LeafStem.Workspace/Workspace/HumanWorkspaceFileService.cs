// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Security.Cryptography;
using System.Text;
using LeafStem.Core.Security;
using LeafStem.Engine.History;
using Microsoft.Win32.SafeHandles;

namespace LeafStem.Orchestrator.Workspace;

/// <summary>S6.60 (F3 A): a file as it was when it was opened. <see cref="Stamp"/> goes back to
/// <see cref="HumanWorkspaceFileService.SaveFileAsync"/>; null: the file did not exist. <see cref="ReadOnlyReason"/>: why it
/// cannot be edited, or null.</summary>
public sealed record OpenedWorkspaceFile(string Path, string Text, string? Stamp, string? ReadOnlyReason);

/// <summary>The file was changed, made or deleted by another program since it was opened; nothing was written.</summary>
public sealed class FileChangedOutsideException(string path)
    : IOException("檔案在打開之後被別的程式改過，沒有存檔：" + System.IO.Path.GetFileName(path));

/// <summary>The file is not UTF-8 text; saving would change its encoding.</summary>
public sealed class NotUtf8Exception(string path)
    : IOException("這個檔案不是 UTF-8，現在只能看，不能存：" + System.IO.Path.GetFileName(path));

public sealed record WorkspaceItemRenamedEventArgs(
    string OldPath,
    string NewPath,
    bool IsDirectory);

/// <summary>
/// Dedicated human-initiated workspace file write/create/rename service.
/// ONLY invoked from explicit UI actions (Ctrl+S, New File, New Folder, Rename).
/// Never injected into any AI Agent, ParallelAgentRunner, or LocalStdioMcpHost so
/// ReadOnlySourceGuard remains 100% enforced on every AI / MCP write path.
/// S6.60 (F3 A): the only place where LeafStem.* writes the person's own files. These are rules inside this program, not
/// permissions of Windows.
/// </summary>
public sealed class HumanWorkspaceFileService
{
    private static readonly HashSet<string> BlockedSystemDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "bin", "obj"
    };

    private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];

    /// <summary>One save after the other. S6.64: for the whole program, so that two windows do not both pass the last look and write one after the other.</summary>
    private static readonly SemaphoreSlim _saving = new(1, 1);
    private readonly ReadOnlySourceGuard? _sourceGuard;
    private LocalHistoryService? _localHistoryService;

    public HumanWorkspaceFileService(
        ReadOnlySourceGuard? sourceGuard = null,
        LocalHistoryService? localHistoryService = null)
    {
        _sourceGuard = sourceGuard;
        _localHistoryService = localHistoryService;
    }

    public void AttachLocalHistoryService(LocalHistoryService? localHistoryService) =>
        _localHistoryService = localHistoryService;

    public LocalHistoryService? LocalHistory => _localHistoryService;

    public event EventHandler<string>? FileSaved;
    public event EventHandler<WorkspaceItemRenamedEventArgs>? ItemRenamed;

    /// <summary>
    /// Verifies that <paramref name="candidatePath"/> resolves strictly inside <paramref name="workspaceRoot"/>
    /// and does not target blocked system directories (.git / bin / obj); S6.60: also when the path goes through a link.
    /// </summary>
    public static string AssertInsideWorkspaceRoot(string workspaceRoot, string candidatePath)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot))
        {
            throw new ArgumentException("工作區根目錄不可為空。", nameof(workspaceRoot));
        }

        if (string.IsNullOrWhiteSpace(candidatePath))
        {
            throw new ArgumentException("目標路徑不可為空。", nameof(candidatePath));
        }

        string fullRoot = Path.GetFullPath(workspaceRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string fullTarget = Path.GetFullPath(candidatePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        // "name:stream" is another stream of the same file, and "folder::$INDEX_ALLOCATION" another name of a folder
        if (fullTarget.IndexOf(':', 2) >= 0) throw new UnauthorizedAccessException($"安全攔截：不支援的路徑 '{candidatePath}'。");
        AssertInside(fullRoot, fullTarget, candidatePath, StemFiles.Inside(fullTarget, fullRoot));
        _ = RealInside(fullRoot, fullTarget);
        return fullTarget;
    }

    /// <summary>Where the file really is; throws when that is not in the workspace.</summary>
    private static string RealInside(string workspaceRoot, string path)
    {
        string root = StemFiles.RealPath(workspaceRoot), real = StemFiles.RealPath(path);
        // S6.62: also when .git itself, or a folder in it, was opened
        if (root.Split(Path.DirectorySeparatorChar).Contains(".git", StringComparer.OrdinalIgnoreCase)) throw new UnauthorizedAccessException($"安全攔截：'{workspaceRoot}' 在 .git 裡。");
        AssertInside(root, real, path, StemFiles.InsideReal(real, root));
        return real;
    }

    /// <summary>Makes the folder when it is missing and holds it: until this is disposed nobody can put a link in its place.</summary>
    private static SafeFileHandle HoldFolder(string real)
    {
        Directory.CreateDirectory(real);
        return StemFiles.Hold(real);
    }

    private static void AssertInside(string root, string target, string shown, bool inside)
    {
        if (!inside)
        {
            throw new UnauthorizedAccessException($"安全攔截：目標路徑 '{shown}' 超出目前工作區根目錄邊界。");
        }

        foreach (string seg in Path.GetRelativePath(root, target).Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            if (BlockedSystemDirectories.Contains(seg))
            {
                throw new UnauthorizedAccessException($"安全攔截：禁止直接操作受保護系統目錄 '{seg}'。");
            }
        }
    }

    public static void ValidateSingleSegmentName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("名稱不可為空白。", nameof(name));
        }

        string trimmed = name.Trim();
        if (trimmed is "." or ".." ||
            trimmed.Contains('/') ||
            trimmed.Contains('\\') ||
            trimmed.Contains("..", StringComparison.Ordinal))
        {
            throw new ArgumentException($"非法名稱：'{name}' 不可包含路徑分隔或穿越字元。", nameof(name));
        }

        char[] invalidChars = Path.GetInvalidFileNameChars();
        if (trimmed.IndexOfAny(invalidChars) >= 0)
        {
            throw new ArgumentException($"非法名稱：'{name}' 包含作業系統不允許的字元。", nameof(name));
        }

        string baseName = Path.GetFileNameWithoutExtension(trimmed);
        if (ReservedWindowsNames.Contains(trimmed) || ReservedWindowsNames.Contains(baseName))
        {
            throw new ArgumentException($"非法名稱：'{name}' 為系統保留名稱。", nameof(name));
        }
    }

    /// <summary>Reads a file for the editor. Keep <see cref="OpenedWorkspaceFile.Stamp"/> for saving.</summary>
    public static async Task<OpenedWorkspaceFile> OpenFileAsync(string workspaceRoot, string filePath, CancellationToken cancellationToken = default)
    {
        string normalized = AssertInsideWorkspaceRoot(workspaceRoot, filePath);
        if (!File.Exists(normalized)) return new OpenedWorkspaceFile(normalized, string.Empty, null, null);
        byte[] bytes = await File.ReadAllBytesAsync(normalized, cancellationToken).ConfigureAwait(false);
        string? text = Utf8Text(bytes);
        return new OpenedWorkspaceFile(normalized, text ?? Encoding.Latin1.GetString(bytes), StampOf(bytes), text is null ? new NotUtf8Exception(normalized).Message : null);
    }

    /// <summary>
    /// Saves the person's file as UTF-8 (a byte order mark stays). In this order: the real place is in the workspace; the file
    /// is still the one that was opened; it is UTF-8; what it held is put into Local History; the new text is written beside it
    /// and takes its place in one step. Anything that fails leaves the file as it was.
    /// </summary>
    /// <param name="openedStamp">From <see cref="OpenFileAsync"/> or the last save; null when the file did not exist.</param>
    /// <returns>The stamp for the next save.</returns>
    public async Task<string> SaveFileAsync(
        string workspaceRoot,
        string filePath,
        string content,
        string? openedStamp,
        CancellationToken cancellationToken = default,
        string historyLabel = "Human Save")
    {
        byte[] text;
        try { text = StrictUtf8.GetBytes(content ?? string.Empty); }
        catch (EncoderFallbackException e) { throw new InvalidDataException("內容有無法存成 UTF-8 的字元，沒有存檔。", e); }
        return await SaveBytesAsync(workspaceRoot, filePath, text, keepBom: true, openedStamp, historyLabel, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Puts a snapshot back, by the same steps as a save, so what is there now becomes a snapshot first.</summary>
    public async Task<string> RestoreSnapshotAsync(
        string workspaceRoot,
        string filePath,
        string snapshotId,
        bool humanConfirmed,
        string? openedStamp,
        CancellationToken cancellationToken = default)
    {
        if (!humanConfirmed)
        {
            throw new InvalidOperationException("安全攔截：還原本機歷史版本必須經由人類明確確認。");
        }

        string normalized = AssertInsideWorkspaceRoot(workspaceRoot, filePath);
        byte[] bytes = History().ReadSnapshotBytes(normalized, snapshotId);
        if (Utf8Text(bytes) is null) throw new InvalidDataException("這份本機歷史快照不是 UTF-8 文字，沒有還原。");
        return await SaveBytesAsync(workspaceRoot, normalized, bytes, keepBom: false, openedStamp, "Local History Restore", cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> SaveBytesAsync(
        string workspaceRoot, string filePath, byte[] bytes, bool keepBom, string? openedStamp, string label, CancellationToken cancel)
    {
        string normalized = AssertInsideWorkspaceRoot(workspaceRoot, filePath);
        string stamp = StampOf(bytes);
        await _saving.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            // only now: while waiting a folder may have become a link. A linked file inside the workspace: the file itself, not the link
            string real = RealInside(workspaceRoot, normalized), folder = Path.GetDirectoryName(real)!;
            if (openedStamp is not null && !Directory.Exists(folder)) throw new FileChangedOutsideException(normalized);
            using var held = HoldFolder(folder);
            bool kept = false;
            byte[]? old = File.Exists(real) ? await File.ReadAllBytesAsync(real, cancel).ConfigureAwait(false) : null;
            if ((old is null ? null : StampOf(old)) != openedStamp) throw new FileChangedOutsideException(normalized);
            if (old is not null)
            {
                if (Utf8Text(old) is null) throw new NotUtf8Exception(normalized);
                if (keepBom && old.AsSpan().StartsWith(Bom) && !bytes.AsSpan().StartsWith(Bom)) bytes = [.. Bom, .. bytes];
                stamp = StampOf(bytes);
                if (!old.AsSpan().SequenceEqual(bytes))
                {
                    History().RecordSnapshot(normalized, old, label, prune: false);
                    kept = true;
                }
            }

            if (stamp != openedStamp) await ReplaceAsync(real, bytes, openedStamp, cancel).ConfigureAwait(false);
            if (kept)          // old snapshots go only when the file is saved; it is, also when they cannot be deleted now
            {
                try { History().Prune(normalized); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }

            // Keep protected in ReadOnlySourceGuard so AI / MCP agents still cannot overwrite this file.
            _sourceGuard?.RegisterProtectedSource(normalized);
        }
        finally
        {
            _saving.Release();
        }
        FileSaved?.Invoke(this, normalized);          // not while saving: who listens may save again
        return stamp;
    }

    /// <summary>For the tests: runs after the new text is beside the file and before it takes its place.</summary>
    internal Action? BeforeReplace { get; set; }

    /// <summary>For the tests: they replace it to see Windows fail half way.</summary>
    internal Action<string, string> Swap { get; set; } = (from, to) => File.Replace(from, to, null);

    private async Task ReplaceAsync(string real, byte[] bytes, string? openedStamp, CancellationToken cancel)
    {
        string folder = Path.GetDirectoryName(real)!;
        bool swapping = false;
        string beside = Path.Combine(folder, "." + Path.GetFileName(real) + "." + Guid.NewGuid().ToString("N")[..8] + ".leaf-tmp");
        try
        {
            await using (var file = new FileStream(beside, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await file.WriteAsync(bytes, cancel).ConfigureAwait(false);
                file.Flush(flushToDisk: true);
            }
            BeforeReplace?.Invoke();
            if (openedStamp is null)
            {
                File.Move(beside, real);          // fails when the file has been made meanwhile
                return;
            }
            for (int tries = 1; ; tries++)
            {
                swapping = false;
                try
                {
                    // once more, right before; while it is held here no other program can write it, but it can be replaced
                    using var held = new FileStream(real, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                    var now = new MemoryStream();
                    await held.CopyToAsync(now, cancel).ConfigureAwait(false);
                    if (StampOf(now.ToArray()) != openedStamp) throw new FileChangedOutsideException(real);
                    swapping = true;
                    Swap(beside, real);          // keeps the file's permissions and creation time
                    return;
                }
                catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException && !File.Exists(real) && File.Exists(beside))
                {
                    swapping = false;          // another program has deleted it or given it another name
                    throw new FileChangedOutsideException(real);
                }
                catch (IOException) when (swapping && !File.Exists(real) && File.Exists(beside))
                {
                    File.Move(beside, real);          // Windows took the old file away and then could not rename the new one
                    return;
                }
                catch (IOException e) when (tries < 6 && InUse(e) && File.Exists(real) && File.Exists(beside))
                {
                    await Task.Delay(50 * tries, cancel).ConfigureAwait(false);          // S6.62: somebody reads it just now: the workbench itself, a virus scanner
                }
            }
        }
        catch
        {
            if (swapping && !File.Exists(real)) throw;          // the new text beside it is then the only one in the folder: keep it
            try { File.Delete(beside); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION, ERROR_UNABLE_TO_REMOVE_REPLACED, ERROR_USER_MAPPED_FILE: both files are as they were.</summary>
    private static bool InUse(IOException e) => (e.HResult & 0xFFFF) is 32 or 33 or 1175 or 1224;

    private LocalHistoryService History() =>
        _localHistoryService ?? throw new InvalidOperationException("沒有本機歷史就不能存檔。");

    /// <summary>The stamp of what a file holds (S6.62: the workbench reads files itself).</summary>
    public static string StampOf(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    /// <summary>The text without a byte order mark, or null: not UTF-8, or with zero bytes (UTF-16 without a mark, or no text).</summary>
    private static string? Utf8Text(byte[] bytes)
    {
        if (bytes.AsSpan().Contains((byte)0)) return null;
        try { return StrictUtf8.GetString(bytes.AsSpan(bytes.AsSpan().StartsWith(Bom) ? Bom.Length : 0)); }
        catch (DecoderFallbackException) { return null; }
    }

    public async Task<string> CreateFileAsync(
        string workspaceRoot,
        string parentDir,
        string fileName,
        string initialContent = "",
        CancellationToken cancellationToken = default)
    {
        ValidateSingleSegmentName(fileName);
        string normalizedParent = AssertInsideWorkspaceRoot(workspaceRoot, parentDir);
        string targetPath = AssertInsideWorkspaceRoot(workspaceRoot, Path.Combine(normalizedParent, fileName.Trim()));

        if (File.Exists(targetPath) || Directory.Exists(targetPath))
        {
            throw new IOException($"已存在同名檔案或資料夾：'{fileName.Trim()}'。");
        }

        string realParent = RealInside(workspaceRoot, normalizedParent);
        using (HoldFolder(realParent))
        await using (var file = new FileStream(Path.Combine(realParent, fileName.Trim()), FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            await file.WriteAsync(StrictUtf8.GetBytes(initialContent ?? string.Empty), cancellationToken).ConfigureAwait(false);
        }

        _sourceGuard?.RegisterProtectedSource(targetPath);
        FileSaved?.Invoke(this, targetPath);
        return targetPath;
    }

    /// <summary>S6.80: a new file from what a stream holds (one file taken out of a .zip), never over one that is there. At most
    /// <paramref name="maxBytes"/> bytes (with <paramref name="exact"/>: just so many). It is written beside, under a name of its own, and
    /// only then takes its name (codex680 #4): a stop on the way leaves no file that looks whole, and nothing but what was begun is taken away.</summary>
    public async Task<string> CreateFileFromAsync(
        string workspaceRoot,
        string parentDir,
        string fileName,
        Stream source,
        long maxBytes,
        bool exact = false,
        CancellationToken cancellationToken = default)
    {
        ValidateSingleSegmentName(fileName);
        string normalizedParent = AssertInsideWorkspaceRoot(workspaceRoot, parentDir);
        string targetPath = AssertInsideWorkspaceRoot(workspaceRoot, Path.Combine(normalizedParent, fileName.Trim()));
        if (File.Exists(targetPath) || Directory.Exists(targetPath)) throw new IOException($"已存在同名檔案或資料夾：'{fileName.Trim()}'。");

        string realParent = RealInside(workspaceRoot, normalizedParent), real = Path.Combine(realParent, fileName.Trim());
        string part = Path.Combine(realParent, "." + Guid.NewGuid().ToString("N")[..12] + ".leaf-part");
        using (HoldFolder(realParent))
        {
            try
            {
                await using (var file = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] buffer = new byte[1 << 16];
                    long total = 0;
                    for (int n; (n = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0;)
                    {
                        total += n;
                        if (total > maxBytes) throw new InvalidDataException("解開後比說好的大，沒有留下。");
                        await file.WriteAsync(buffer.AsMemory(0, n), cancellationToken).ConfigureAwait(false);
                    }
                    if (exact && total != maxBytes) throw new InvalidDataException("解開後和說好的大小不同，沒有留下。");
                    await file.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
                File.Move(part, real, overwrite: false);          // a file that took the name meanwhile stays: IOException
            }
            catch
            {
                try { File.Delete(part); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                throw;
            }
        }

        _sourceGuard?.RegisterProtectedSource(targetPath);
        FileSaved?.Invoke(this, targetPath);
        return targetPath;
    }

    public Task<string> CreateFolderAsync(
        string workspaceRoot,
        string parentDir,
        string folderName,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateSingleSegmentName(folderName);
        string normalizedParent = AssertInsideWorkspaceRoot(workspaceRoot, parentDir);
        string targetPath = AssertInsideWorkspaceRoot(workspaceRoot, Path.Combine(normalizedParent, folderName.Trim()));

        if (Directory.Exists(targetPath) || File.Exists(targetPath))
        {
            throw new IOException($"已存在同名資料夾或檔案：'{folderName.Trim()}'。");
        }

        string realParent = RealInside(workspaceRoot, normalizedParent);
        using (HoldFolder(realParent)) Directory.CreateDirectory(Path.Combine(realParent, folderName.Trim()));
        return Task.FromResult(targetPath);
    }

    public Task<string> RenameItemAsync(
        string workspaceRoot,
        string targetPath,
        string newName,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateSingleSegmentName(newName);
        string normalizedOld = AssertInsideWorkspaceRoot(workspaceRoot, targetPath);

        bool isFile = File.Exists(normalizedOld);
        bool isDir = !isFile && Directory.Exists(normalizedOld);
        if (!isFile && !isDir)
        {
            throw new FileNotFoundException($"找不到要重新命名的項目：'{targetPath}'。");
        }

        string? parentDir = Path.GetDirectoryName(normalizedOld);
        if (string.IsNullOrWhiteSpace(parentDir))
        {
            throw new InvalidOperationException("無法重新命名根目錄。");
        }

        string normalizedNew = AssertInsideWorkspaceRoot(workspaceRoot, Path.Combine(parentDir, newName.Trim()));
        if (string.Equals(normalizedOld, normalizedNew, StringComparison.Ordinal))
        {
            return Task.FromResult(normalizedNew);
        }

        // S6.62: only the case is another: the item itself is what is there (in a folder that tells case apart, moving fails by itself)
        bool onlyCase = string.Equals(normalizedOld, normalizedNew, StringComparison.OrdinalIgnoreCase);
        if (!onlyCase && (File.Exists(normalizedNew) || Directory.Exists(normalizedNew)))
        {
            throw new IOException($"目標名稱已存在：'{newName.Trim()}'。");
        }

        string realParent = RealInside(workspaceRoot, parentDir);
        using var held = StemFiles.Hold(realParent);
        string from = Path.Combine(realParent, Path.GetFileName(normalizedOld)), to = Path.Combine(realParent, newName.Trim());
        if (isFile)
        {
            File.Move(from, to);
            _sourceGuard?.RegisterProtectedSource(normalizedNew);
        }
        else
        {
            Directory.Move(from, to);
        }

        ItemRenamed?.Invoke(this, new WorkspaceItemRenamedEventArgs(normalizedOld, normalizedNew, isDir));
        return Task.FromResult(normalizedNew);
    }
}
