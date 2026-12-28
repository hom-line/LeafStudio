using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Leaf.Artifacts;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Workspace;

/// <summary>What to do when the target already has something with the same name (X3 A). <see cref="Ask"/>: nothing is
/// done for that item and it comes back as FILE_EXISTS, so the page can ask 跳過 or 保留兩個. Never overwrite.</summary>
public enum ConflictChoice { Ask, Skip, KeepBoth }

public enum ItemOutcome { Done, Skipped, Failed }

/// <summary>One item of a batch: done (with its new path), skipped (with why) or failed (with the error). One item
/// failing never stops the others.</summary>
public sealed record ItemResult(string RelativePath, ItemOutcome Outcome, string? NewRelativePath, Failure? Failure, int LinksSkipped = 0);

public sealed record BatchResult(IReadOnlyList<ItemResult> Items)
{
    public int Done => Items.Count(i => i.Outcome == ItemOutcome.Done);
    public int Skipped => Items.Count(i => i.Outcome == ItemOutcome.Skipped);
    public int Failed => Items.Count(i => i.Outcome == ItemOutcome.Failed);
    public int LinksSkipped => Items.Sum(i => i.LinksSkipped);
}

public enum PreviewKind { Text, Image, Info }

/// <summary>X6 A: a text (at most <see cref="FileOps.MaxTextBytes"/> and <see cref="FileOps.MaxTextLines"/> lines,
/// UTF-8 only), an image's bytes (the page scales it), or only the facts with <see cref="Reason"/> (other_type,
/// not_utf8, too_large, format, cannot_read).</summary>
public sealed record FilePreview(PreviewKind Kind, string? Text, byte[]? Image, bool Truncated, string? Reason, long Length,
    DateTimeOffset Modified, string FullPath);

/// <summary>S6.10 (spec X2-X6, X9 A; ADR-0028, ADR-0029): writing in project folders, as the local person. Only in a
/// folder its project marked 可以寫入 (ROOT_READ_ONLY otherwise), only with Edit on the project, only inside registered
/// folders of the same project, never through a link. Before anything is written the item is compared with what the
/// page listed (<see cref="FileEntry"/>: size and modified time; FILE_CHANGED when it differs). Nothing is ever deleted
/// or overwritten (FILE_EXISTS); a registered source is never moved or renamed (SOURCE_IN_USE); moving is on one drive
/// only. Every attempt is one row of file_operations. Copying runs outside the service's lock: only the checks before
/// it and the record after it hold the lock.</summary>
public sealed partial class FileOps
{
    public const int MaxBatch = 500;
    public const int MaxFilesInFolder = 10_000;
    public const int MaxTextBytes = 256 * 1024;
    public const int MaxTextLines = 2000;
    public const long MaxImageBytes = 20L << 20;
    public static readonly TimeSpan TempMaxAge = TimeSpan.FromDays(1);

    private static readonly HashSet<string> TextTypes = new(StringComparer.OrdinalIgnoreCase) { ".txt", ".md", ".csv", ".json", ".xml", ".log" };
    private static readonly HashSet<string> ImageTypes = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" };

    private readonly WorkspaceService _s;

    internal FileOps(WorkspaceService service) => _s = service;

    private static ActorContext Me => WorkspaceService.LocalUser;

    [GeneratedRegex("^\\.leaf-[0-9a-f]{32}\\.tmp$")]
    private static partial Regex TempPattern();

    /// <summary>A half-written copy of Leaf's own (".leaf-" + 32 hex digits + ".tmp"): hidden from listings.</summary>
    public static bool IsTempName(string? name) => name is not null && TempPattern().IsMatch(name);

    // ------------------------------------------------------------------ folder access and the record

    /// <summary>X2 A: 改成可以寫入／改回唯讀 (the registry checks: a person with Manage; the folder again).</summary>
    public Result<RootInfo> SetRootAccess(RootId root, RootAccess access) => _s.Locked(() => _s.Reg.SetRootAccess(Me, root, access));

    /// <summary>X9 A: the project's newest file operations, newest first.</summary>
    public Result<IReadOnlyList<FileOperationInfo>> Recent(ProjectId project, int limit = 100) =>
        _s.Locked(() => _s.Reg.ListFileOperations(Me, project, limit));

    // ------------------------------------------------------------------ 新資料夾, 改名

    /// <summary>新資料夾 in <paramref name="parent"/> ("" = the project folder itself). Returns its relative path.</summary>
    public Result<string> CreateFolder(RootId root, string parent, string name) => _s.Locked(() => _s.Reg.Writing(() =>
    {
        var w = Writable(root);
        if (!w.Ok) return Result<string>.Fail(w.Failure!);
        var r = w.Value;
        var folder = Folder(r, parent);
        string rel = Join(folder.Ok ? folder.Value.Rel : parent ?? "", name ?? "");
        var result = folder.Ok ? MakeFolder(folder.Value.Full, folder.Value.Rel, name) : Result<string>.Fail(folder.Failure!);
        Record("mkdir", r, rel, null, null, null, null, result.Ok ? "ok" : result.Failure!.Code);
        return result;
    }));

    private static Result<string> MakeFolder(string parentFull, string parentRel, string? name)
    {
        if (!Names.IsFileName(name)) return Result<string>.Fail(LeafErrors.FileNameInvalid, "name");
        string full = Path.Combine(parentFull, name!);
        if (Taken(full)) return Result<string>.Fail(LeafErrors.FileExists, "target");
        try { Directory.CreateDirectory(full); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Result<string>.Fail(LeafErrors.SourceUnstable, "cannot_write"); }
        return Result<string>.Success(Join(parentRel, name!));
    }

    /// <summary>改名 the listed item <paramref name="item"/>. Changing only the case of letters is allowed.</summary>
    public Result<string> Rename(RootId root, FileEntry item, string newName) => _s.Locked(() => _s.Reg.Writing(() =>
    {
        var w = Writable(root);
        if (!w.Ok) return Result<string>.Fail(w.Failure!);
        var r = w.Value;
        string from = item?.RelativePath ?? "";
        var result = RenameItem(r, item, newName);
        Record("rename", r, from, null, result.Ok ? result.Value : null, null, null, result.Ok ? "ok" : result.Failure!.Code);
        return result;
    }));

    private Result<string> RenameItem(RootInfo r, FileEntry? item, string? newName)
    {
        var at = Item(r, item);
        if (!at.Ok) return Result<string>.Fail(at.Failure!);
        if (!Names.IsFileName(newName)) return Result<string>.Fail(LeafErrors.FileNameInvalid, "name");
        if (InUse(at.Value)) return Result<string>.Fail(LeafErrors.SourceInUse, "source");
        string parentFull = Path.GetDirectoryName(at.Value)!, parentRel = Path.GetDirectoryName(item!.RelativePath) ?? "";
        string target = Path.Combine(parentFull, newName!);
        bool caseOnly = string.Equals(target, at.Value, StringComparison.OrdinalIgnoreCase);
        if (string.Equals(target, at.Value, StringComparison.Ordinal)) return Result<string>.Success(item.RelativePath);
        if (!caseOnly && Taken(target)) return Result<string>.Fail(LeafErrors.FileExists, "target");
        try
        {
            if (item.IsFolder) Directory.Move(at.Value, target);
            else File.Move(at.Value, target, overwrite: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Result<string>.Fail(LeafErrors.SourceUnstable, "cannot_write"); }
        return Result<string>.Success(Join(parentRel, newName!));
    }

    // ------------------------------------------------------------------ 搬移到…

    /// <summary>搬移到… <paramref name="targetFolder"/> of <paramref name="targetRoot"/> (same project, writable, same
    /// drive). Each item is checked and moved on its own.</summary>
    public Result<BatchResult> Move(RootId root, IReadOnlyList<FileEntry> items, RootId targetRoot, string targetFolder, ConflictChoice onConflict) =>
        _s.Locked(() => _s.Reg.Writing(() =>
        {
            var pair = Pair(root, items, targetRoot, targetFolder);
            if (!pair.Ok) return Result<BatchResult>.Fail(pair.Failure!);
            var (src, dst, folder) = pair.Value;
            if (src.Access != RootAccess.ReadWrite) return Result<BatchResult>.Fail(LeafErrors.RootReadOnly, "source_root");   // moving takes it away from there
            bool sameDrive = string.Equals(Path.GetPathRoot(src.Path), Path.GetPathRoot(dst.Path), StringComparison.OrdinalIgnoreCase);
            var results = new List<ItemResult>();
            foreach (var item in items)
            {
                var one = MoveItem(src, item, folder, sameDrive, onConflict);
                results.Add(one);
                Record("move", src, item?.RelativePath ?? "", dst.Id, one.NewRelativePath, null, null, Outcome(one));
            }
            return Result<BatchResult>.Success(new BatchResult(results));
        }));

    private ItemResult MoveItem(RootInfo src, FileEntry? item, (string Full, string Rel) folder, bool sameDrive, ConflictChoice onConflict)
    {
        string rel = item?.RelativePath ?? "";
        ItemResult Fail(Failure f) => new(rel, ItemOutcome.Failed, null, f);
        var at = Item(src, item);
        if (!at.Ok) return Fail(at.Failure!);
        if (!sameDrive) return Fail(new Failure(LeafErrors.RootInvalid, "other_drive"));
        if (Within(folder.Full, at.Value)) return Fail(new Failure(LeafErrors.SourceOutsideRoot, "into_itself"));
        if (InUse(at.Value)) return Fail(new Failure(LeafErrors.SourceInUse, "source"));
        if (string.Equals(Path.GetDirectoryName(at.Value), folder.Full, StringComparison.OrdinalIgnoreCase))
            return new ItemResult(rel, ItemOutcome.Skipped, null, new Failure(LeafErrors.FileExists, "same_folder"));
        var name = TargetName(folder.Full, Path.GetFileName(at.Value), item!.IsFolder, onConflict);
        if (!name.Ok) return name.Failure!.Detail == "skipped" ? new ItemResult(rel, ItemOutcome.Skipped, null, new Failure(LeafErrors.FileExists, "target")) : Fail(name.Failure!);
        string target = Path.Combine(folder.Full, name.Value);
        try
        {
            if (item.IsFolder) Directory.Move(at.Value, target);
            else File.Move(at.Value, target, overwrite: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Fail(new Failure(LeafErrors.SourceUnstable, "cannot_write")); }
        return new ItemResult(rel, ItemOutcome.Done, Join(folder.Rel, name.Value), null);
    }

    // ------------------------------------------------------------------ 複製到…

    private sealed record CopyPlan(FileEntry Item, string From, string? Failure, LeafError? Error);

    /// <summary>複製到… <paramref name="targetFolder"/> of <paramref name="targetRoot"/> (same project, writable). A file
    /// goes to a temporary file in the target folder first, is compared by SHA-256 with what was read, then gets its
    /// name; a folder is copied file by file, its links skipped. The copying itself runs outside the lock.</summary>
    public Result<BatchResult> Copy(RootId root, IReadOnlyList<FileEntry> items, RootId targetRoot, string targetFolder, ConflictChoice onConflict)
    {
        // 1. checks, under the lock (nothing is recorded yet)
        var planned = _s.Locked(() => _s.Reg.Reading(() =>
        {
            var pair = Pair(root, items, targetRoot, targetFolder);
            if (!pair.Ok) return Result<(RootInfo, RootInfo, (string, string), List<CopyPlan>)>.Fail(pair.Failure!);
            var (src, dst, folder) = pair.Value;
            var plans = new List<CopyPlan>();
            foreach (var item in items)
            {
                var at = Item(src, item);
                if (!at.Ok) plans.Add(new CopyPlan(item, "", at.Failure!.Detail, at.Failure.Error));
                else if (item.IsFolder && Within(folder.Full, at.Value)) plans.Add(new CopyPlan(item, at.Value, "into_itself", LeafErrors.SourceOutsideRoot));
                else plans.Add(new CopyPlan(item, at.Value, null, null));
            }
            return Result<(RootInfo, RootInfo, (string, string), List<CopyPlan>)>.Success((src, dst, folder, plans));
        }));
        if (!planned.Ok) return Result<BatchResult>.Fail(planned.Failure!);
        var (s, d, (full, rel), list) = planned.Value;

        // 2. the copying, outside the lock
        var results = new List<(ItemResult Result, string? Sha)>();
        foreach (var p in list)
        {
            if (p.Error is not null) { results.Add((new ItemResult(p.Item.RelativePath, ItemOutcome.Failed, null, new Failure(p.Error, p.Failure ?? "")), null)); continue; }
            results.Add(CopyItem(p, full, rel, onConflict));
        }

        // 3. the record, under the lock
        var recorded = _s.Locked(() => _s.Reg.Writing(() =>
        {
            foreach (var (r, sha) in results)
                Record("copy", s, r.RelativePath, d.Id, r.NewRelativePath, sha, r.LinksSkipped > 0 ? "links_skipped=" + r.LinksSkipped : null, Outcome(r));
            return Result<bool>.Success(true);
        }));
        if (!recorded.Ok) return Result<BatchResult>.Fail(recorded.Failure!);
        return Result<BatchResult>.Success(new BatchResult(results.Select(x => x.Result).ToList()));
    }

    private static (ItemResult, string?) CopyItem(CopyPlan p, string folderFull, string folderRel, ConflictChoice onConflict)
    {
        string rel = p.Item.RelativePath;
        var name = TargetName(folderFull, Path.GetFileName(p.From), p.Item.IsFolder, onConflict);
        if (!name.Ok)
            return name.Failure!.Detail == "skipped"
                ? (new ItemResult(rel, ItemOutcome.Skipped, null, new Failure(LeafErrors.FileExists, "target")), null)
                : (new ItemResult(rel, ItemOutcome.Failed, null, name.Failure), null);
        string target = Path.Combine(folderFull, name.Value);
        try
        {
            if (!p.Item.IsFolder)
            {
                var one = CopyFile(p.From, target, p.Item);
                return one.Ok ? (new ItemResult(rel, ItemOutcome.Done, Join(folderRel, name.Value), null), one.Value)
                    : (new ItemResult(rel, ItemOutcome.Failed, null, one.Failure), null);
            }
            if (!Directory.Exists(p.From) || Changed(p.Item, p.From)) return (new ItemResult(rel, ItemOutcome.Failed, null, new Failure(LeafErrors.FileChanged, "item")), null);
            Directory.CreateDirectory(target);
            int links = 0, files = 0;
            var failed = CopyTree(p.From, target, ref links, ref files);
            return failed is null ? (new ItemResult(rel, ItemOutcome.Done, Join(folderRel, name.Value), null, links), null)
                : (new ItemResult(rel, ItemOutcome.Failed, Join(folderRel, name.Value), failed, links), null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (new ItemResult(rel, ItemOutcome.Failed, null, new Failure(LeafErrors.SourceUnstable, "cannot_write")), null);
        }
    }

    /// <summary>A folder's files and folders into <paramref name="to"/> (already made), one by one; links are not
    /// followed and not copied. The first failure stops it (what was copied stays: it is never deleted).</summary>
    private static Failure? CopyTree(string from, string to, ref int links, ref int files)
    {
        foreach (var info in new DirectoryInfo(from).EnumerateFileSystemInfos())
        {
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.LinkTarget is not null) { links++; continue; }
            if (IsTempName(info.Name)) continue;
            string target = Path.Combine(to, info.Name);
            if (info is DirectoryInfo)
            {
                if (Taken(target)) return new Failure(LeafErrors.FileExists, "inside");
                Directory.CreateDirectory(target);
                var inner = CopyTree(info.FullName, target, ref links, ref files);
                if (inner is not null) return inner;
                continue;
            }
            if (++files > MaxFilesInFolder) return new Failure(LeafErrors.ListTooLong, "files");
            var f = (FileInfo)info;
            var one = CopyFile(f.FullName, target, new FileEntry(f.Name, f.Name, false, f.Length, new DateTimeOffset(f.LastWriteTimeUtc, TimeSpan.Zero)));
            if (!one.Ok) return one.Failure;
        }
        return null;
    }

    /// <summary>One file: read once (hashing it), written to ".leaf-&lt;id&gt;.tmp" next to the target, read again and
    /// compared, the source compared with the listing again, then renamed (never over an existing file). The temporary
    /// file is removed when anything fails. Returns the SHA-256.</summary>
    private static Result<string> CopyFile(string from, string target, FileEntry listed)
    {
        string temp = Path.Combine(Path.GetDirectoryName(target)!, ".leaf-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            if (Changed(listed, from)) return Result<string>.Fail(LeafErrors.FileChanged, "item");
            string read;
            using (var input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[1 << 16];
                int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    hash.AppendData(buffer, 0, n);
                    output.Write(buffer, 0, n);
                }
                output.Flush(flushToDisk: true);
                read = Convert.ToHexStringLower(hash.GetHashAndReset());
            }
            var (written, _) = Names.HashFile(temp);
            if (written != read) { RemoveTemp(temp); return Result<string>.Fail(LeafErrors.HashMismatch, "copy"); }
            if (Changed(listed, from)) { RemoveTemp(temp); return Result<string>.Fail(LeafErrors.FileChanged, "item"); }
            File.SetLastWriteTimeUtc(temp, listed.Modified.UtcDateTime);
            try { File.Move(temp, target, overwrite: false); }
            catch (IOException) when (Taken(target)) { RemoveTemp(temp); return Result<string>.Fail(LeafErrors.FileExists, "target"); }
            return Result<string>.Success(read);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            RemoveTemp(temp);
            return Result<string>.Fail(LeafErrors.SourceUnstable, "cannot_copy");
        }
    }

    /// <summary>The only file Leaf ever deletes in a project folder: its own half-written copy, by its own name.</summary>
    internal static void RemoveTemp(string path)
    {
        if (!IsTempName(Path.GetFileName(path))) return;
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // ------------------------------------------------------------------ 預覽 (X6 A)

    /// <summary>The listed file's preview. The checks run under the lock, the reading outside it; a cancelled preview
    /// (the selection changed) stops reading.</summary>
    public Result<FilePreview> Preview(RootId root, FileEntry item, CancellationToken cancel = default)
    {
        var at = _s.Locked(() =>
        {
            var r = _s.Reg.ResolveRoot(Me, root);
            if (!r.Ok) return Result<string>.Fail(r.Failure!);
            if (item is null || item.IsFolder) return Result<string>.Fail(LeafErrors.SourceOutsideRoot, "not_a_file");
            return Item(r.Value, item);
        });
        if (!at.Ok) return Result<FilePreview>.Fail(at.Failure!);
        string full = at.Value, ext = Path.GetExtension(full);
        FilePreview Info(string reason) => new(PreviewKind.Info, null, null, false, reason, item.Length, item.Modified, full);
        try
        {
            if (TextTypes.Contains(ext) || WorkspaceService.MediaTypeOf(full).StartsWith("text/", StringComparison.Ordinal))
                return Result<FilePreview>.Success(ReadText(full, item, cancel) is { } text ? text : Info("not_utf8"));
            if (ImageTypes.Contains(ext))
            {
                if (item.Length > MaxImageBytes) return Result<FilePreview>.Success(Info("too_large"));
                var bytes = ReadAll(full, MaxImageBytes, cancel);
                if (bytes is null) return Result<FilePreview>.Success(Info("too_large"));
                return Result<FilePreview>.Success(IsImage(bytes) ? new FilePreview(PreviewKind.Image, null, bytes, false, null, item.Length, item.Modified, full) : Info("format"));
            }
            return Result<FilePreview>.Success(Info("other_type"));
        }
        catch (OperationCanceledException) { return Result<FilePreview>.Fail(LeafErrors.SourceUnstable, "cancelled"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Result<FilePreview>.Success(Info("cannot_read")); }
    }

    private static FilePreview? ReadText(string full, FileEntry item, CancellationToken cancel)
    {
        var bytes = ReadAll(full, MaxTextBytes, cancel, cut: true)!;
        bool truncated = new FileInfo(full).Length > bytes.Length;
        int length = bytes.Length;
        if (truncated)
        {
            // do not cut a character in two: drop an unfinished UTF-8 sequence at the end
            int back = 0;
            while (back < 3 && back < length && (bytes[length - 1 - back] & 0xC0) == 0x80) back++;
            if (back < length)
            {
                byte lead = bytes[length - 1 - back];
                int need = lead >= 0xF0 ? 4 : lead >= 0xE0 ? 3 : lead >= 0xC0 ? 2 : 1;
                if (need > back + 1) length -= back + 1;
            }
        }
        string text;
        try { text = new UTF8Encoding(false, true).GetString(bytes, 0, length); }
        catch (DecoderFallbackException) { return null; }
        if (text.Contains('\0')) return null;
        if (text.Length > 0 && text[0] == '﻿') text = text[1..];
        var lines = text.Split('\n');
        if (lines.Length > MaxTextLines)
        {
            text = string.Join('\n', lines.Take(MaxTextLines));
            truncated = true;
        }
        return new FilePreview(PreviewKind.Text, text, null, truncated, null, item.Length, item.Modified, full);
    }

    /// <summary>At most <paramref name="max"/> bytes; null when the file is longer and <paramref name="cut"/> is false.</summary>
    internal static byte[]? ReadAll(string full, long max, CancellationToken cancel, bool cut = false)
    {
        using var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, FileOptions.SequentialScan);
        if (fs.Length > max && !cut) return null;
        var buffer = new byte[Math.Min(fs.Length, max)];
        int at = 0;
        while (at < buffer.Length)
        {
            cancel.ThrowIfCancellationRequested();
            int n = fs.Read(buffer, at, Math.Min(1 << 16, buffer.Length - at));
            if (n == 0) break;
            at += n;
        }
        return at == buffer.Length ? buffer : buffer[..at];
    }

    /// <summary>S6.19 (A4 A): a file opened for reading in order, others may read it but not write it meanwhile (an
    /// audio file is copied into an artifact as a stream, never read whole into memory).</summary>
    internal static FileStream OpenShared(string full) =>
        new(full, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);

    internal static bool IsImage(byte[] b) =>
        b.AsSpan().StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }) || b.AsSpan().StartsWith(new byte[] { 0xFF, 0xD8, 0xFF })
        || b.AsSpan().StartsWith("BM"u8) || b.AsSpan().StartsWith("GIF8"u8)
        || (b.Length >= 12 && b.AsSpan().StartsWith("RIFF"u8) && b.AsSpan(8, 4).SequenceEqual("WEBP"u8));   // S6.16 (U8 A)

    // ------------------------------------------------------------------ checks

    /// <summary>The folder for writing: Edit on its project, checked again (Roots.Check), and marked 可以寫入.</summary>
    private Result<RootInfo> Writable(RootId root)
    {
        var r = _s.Reg.ResolveRootFor(Me, root, Permission.Edit);
        if (!r.Ok) return r;
        return r.Value.Access == RootAccess.ReadWrite ? r : Result<RootInfo>.Fail(LeafErrors.RootReadOnly, "root");
    }

    /// <summary>The source folder (Edit, checked again), the target folder (same project, writable) and the target
    /// subfolder's full and relative paths. At most <see cref="MaxBatch"/> items.</summary>
    private Result<(RootInfo Src, RootInfo Dst, (string Full, string Rel) Folder)> Pair(RootId root, IReadOnlyList<FileEntry> items, RootId targetRoot, string targetFolder)
    {
        if (items is null || items.Count == 0 || items.Any(i => i is null)) return Result<(RootInfo, RootInfo, (string, string))>.Fail(LeafErrors.FieldMissing, "items");
        if (items.Count > MaxBatch) return Result<(RootInfo, RootInfo, (string, string))>.Fail(LeafErrors.ListTooLong, "items");
        var src = _s.Reg.ResolveRootFor(Me, root, Permission.Edit);
        if (!src.Ok) return Result<(RootInfo, RootInfo, (string, string))>.Fail(src.Failure!);
        var dst = Writable(targetRoot);
        if (!dst.Ok) return Result<(RootInfo, RootInfo, (string, string))>.Fail(dst.Failure!);
        if (dst.Value.ProjectId != src.Value.ProjectId) return Result<(RootInfo, RootInfo, (string, string))>.Fail(LeafErrors.WorkspaceMismatch, "other_project");
        var folder = Folder(dst.Value, targetFolder);
        if (!folder.Ok) return Result<(RootInfo, RootInfo, (string, string))>.Fail(folder.Failure!);
        return Result<(RootInfo, RootInfo, (string, string))>.Success((src.Value, dst.Value, folder.Value));
    }

    /// <summary>A folder inside the project folder ("" = the project folder), with no link on the way.</summary>
    private static Result<(string Full, string Rel)> Folder(RootInfo root, string? relative)
    {
        if (string.IsNullOrEmpty(relative)) return Result<(string, string)>.Success((root.Path, ""));
        var rel = Names.Relative(relative);
        if (!rel.Ok) return Result<(string, string)>.Fail(rel.Failure!);
        Result<string> inside;
        try { inside = Names.Inside(root.Path, rel.Value); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Result<(string, string)>.Fail(LeafErrors.SourceUnstable, "cannot_read"); }
        if (!inside.Ok) return Result<(string, string)>.Fail(inside.Failure!);
        if (!Directory.Exists(inside.Value)) return Result<(string, string)>.Fail(LeafErrors.SourceOutsideRoot, "not_a_folder");
        return Result<(string, string)>.Success((inside.Value, rel.Value));
    }

    /// <summary>The listed item's full path: inside the folder, no link on the way or itself, and still as listed.</summary>
    internal static Result<string> Item(RootInfo root, FileEntry? item)
    {
        if (item is null) return Result<string>.Fail(LeafErrors.FieldMissing, "item");
        var rel = Names.Relative(item.RelativePath);
        if (!rel.Ok) return Result<string>.Fail(rel.Failure!);
        Result<string> inside;
        try { inside = Names.Inside(root.Path, rel.Value); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Result<string>.Fail(LeafErrors.SourceUnstable, "cannot_read"); }
        if (!inside.Ok) return inside;
        if (Changed(item, inside.Value)) return Result<string>.Fail(LeafErrors.FileChanged, "item");
        return inside;
    }

    /// <summary>X4 A: not as listed. A file: gone, or another size or modified time. A folder: gone or now a file.</summary>
    internal static bool Changed(FileEntry listed, string full)
    {
        if (listed.IsFolder) return !Directory.Exists(full) || File.Exists(full);
        var f = new FileInfo(full);
        return !f.Exists || f.Length != listed.Length || f.LastWriteTimeUtc != listed.Modified.UtcDateTime;
    }

    /// <summary>X5 A: is the item, or anything under it, a registered source (of any project: one folder can be
    /// registered by two projects)?</summary>
    private bool InUse(string full)
    {
        var rows = _s.Reg.Connection.Query("SELECT r.path, s.relative_path FROM sources s JOIN project_roots r ON r.id = s.root_id AND r.linked = 1 WHERE NOT " + Schema.Cancelled("s"));
        foreach (var row in rows)
        {
            string source = Path.Combine(row[0]!, row[1]!);
            if (string.Equals(source, full, StringComparison.OrdinalIgnoreCase) || Within(source, full)) return true;
        }
        return false;
    }

    /// <summary><paramref name="path"/> is <paramref name="folder"/> or under it.</summary>
    private static bool Within(string path, string folder) =>
        string.Equals(path, folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    private static bool Taken(string full) => File.Exists(full) || Directory.Exists(full);

    /// <summary>The name to use in the target folder: the same name when it is free; otherwise FILE_EXISTS (Ask),
    /// "skipped" (Skip) or the first free "name (2).ext", "name (3).ext"… (KeepBoth).</summary>
    private static Result<string> TargetName(string folder, string name, bool isFolder, ConflictChoice onConflict)
    {
        if (!Taken(Path.Combine(folder, name))) return Result<string>.Success(name);
        if (onConflict == ConflictChoice.Ask) return Result<string>.Fail(LeafErrors.FileExists, "target");
        if (onConflict == ConflictChoice.Skip) return Result<string>.Fail(LeafErrors.FileExists, "skipped");
        string stem = isFolder ? name : Path.GetFileNameWithoutExtension(name), ext = isFolder ? "" : Path.GetExtension(name);
        for (int i = 2; i < 1000; i++)
        {
            string candidate = stem + " (" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")" + ext;
            if (!Names.IsFileName(candidate)) return Result<string>.Fail(LeafErrors.FileNameInvalid, "keep_both");
            if (!Taken(Path.Combine(folder, candidate))) return Result<string>.Success(candidate);
        }
        return Result<string>.Fail(LeafErrors.FileExists, "keep_both");
    }

    private static string Join(string folder, string name) => folder.Length == 0 ? name : folder + "\\" + name;

    private static string Outcome(ItemResult r) => r.Outcome switch
    {
        ItemOutcome.Done => "ok",
        ItemOutcome.Skipped => "skipped",
        _ => r.Failure!.Code,
    };

    private void Record(string action, RootInfo root, string path, RootId? targetRoot, string? targetPath, string? sha, string? detail, string result) =>
        _s.Reg.RecordFileOperation(Me, root.ProjectId, action, root.Id, path, targetRoot, targetPath, sha, detail, result);
}
