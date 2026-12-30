extern alias leafcore;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>The registry's codes the 檔案總管 shares (K3: written only in Leaf.Contracts).</summary>
public static class ExplorerCodes
{
    public static readonly string NameInvalid = leafcore::Leaf.Contracts.LeafErrors.NameInvalid.Code;
    public static readonly string FileExists = leafcore::Leaf.Contracts.LeafErrors.FileExists.Code;
    public static readonly string FileChanged = leafcore::Leaf.Contracts.LeafErrors.FileChanged.Code;
    public static readonly string HashMismatch = leafcore::Leaf.Contracts.LeafErrors.HashMismatch.Code;
    public static readonly string SourceInUse = leafcore::Leaf.Contracts.LeafErrors.SourceInUse.Code;
}

/// <summary>S6.21 (E4 A): where 刪除 sends things. The real one is Windows' 資源回收筒; tests use a folder of their own.</summary>
public interface IRecycleBin
{
    /// <summary>Whether things on <paramref name="fullPath"/>'s drive can go to the 資源回收筒 (only local fixed drives
    /// have one; on a USB stick Windows would delete for good, so the 檔案總管 does not delete there).</summary>
    bool Available(string fullPath);

    /// <summary>Sends <paramref name="fullPath"/> to the 資源回收筒. Returns null when done, else an error code
    /// ("cancelled", "recycle_failed").</summary>
    string? Recycle(string fullPath);
}

/// <summary>Windows' 資源回收筒 through SHFileOperation with FOF_ALLOWUNDO. FOF_WANTNUKEWARNING: when Windows cannot
/// keep something (too big for the 資源回收筒) it asks the person before deleting it for good, instead of doing it
/// quietly.</summary>
public sealed class WindowsRecycleBin : IRecycleBin
{
    private const uint FoDelete = 3;
    private const ushort FofSilent = 0x4, FofNoConfirmation = 0x10, FofAllowUndo = 0x40, FofNoErrorUi = 0x400, FofWantNukeWarning = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOpStruct
    {
        public IntPtr Hwnd;
        public uint Func;
        public string From;
        public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool AnyOperationsAborted;
        public IntPtr NameMappings;
        public string? ProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
    private static extern int SHFileOperation(ref ShFileOpStruct op);

    public bool Available(string fullPath) =>
        Path.GetPathRoot(fullPath) is { Length: 3 } root && ExplorerPaths.DriveTypeOf(root) == DriveType.Fixed;

    public string? Recycle(string fullPath)
    {
        if (!Available(fullPath)) return "no_recycle_bin";
        var op = new ShFileOpStruct
        {
            Func = FoDelete,
            From = Path.GetFullPath(fullPath) + "\0",
            Flags = (ushort)(FofAllowUndo | FofNoConfirmation | FofSilent | FofNoErrorUi | FofWantNukeWarning),
        };
        int code = SHFileOperation(ref op);
        if (op.AnyOperationsAborted) return "cancelled";
        if (code != 0 || File.Exists(fullPath) || Directory.Exists(fullPath)) return "recycle_failed";
        return null;
    }
}

/// <summary>What to do when the target folder already has the name (E4 A). <see cref="Ask"/> does nothing for that item
/// and reports "exists", so the page can ask 取代／略過／保留兩者.</summary>
public enum ExplorerConflict { Ask, Replace, Skip, KeepBoth }

/// <summary>One item's outcome: "done", "skipped", "exists" (the name is taken and <see cref="ExplorerConflict.Ask"/>
/// was given) or "failed" with <see cref="Code"/>. <see cref="Sha256"/>: of a file copied into a project folder.</summary>
public sealed record ExplorerOpResult(string Source, string Outcome, string? Target = null, string? Code = null, int LinksSkipped = 0,
    string? Sha256 = null)
{
    public bool Ok => Outcome == "done";
}

/// <summary>S6.21 (E2, E4, E9 A): changes made in the 檔案總管. Every change is checked first: the folder must allow
/// changes (<see cref="ExplorerPolicy"/>), a listed file must be unchanged since it was listed (FILE_CHANGED), a
/// registered project source is never moved, renamed or removed (SOURCE_IN_USE), names follow S6.3, links are not
/// followed. Nothing of the person's is deleted for good: 刪除 and 取代 send things to the 資源回收筒 (取代 only once
/// the new one is ready: S6.25); only a copy that was not finished is removed. Every attempt is one line of
/// <c>explorer\operations.jsonl</c>; in a project folder also one row of the project's file_operations.</summary>
public sealed partial class ExplorerOps
{
    private readonly ExplorerPolicy _policy;
    private readonly IRecycleBin _bin;
    private readonly string _log;
    private readonly Func<string, bool> _inUse;
    private readonly Action<string, string, string?, string>? _project;
    private readonly TimeProvider _clock;
    private static readonly object LogGate = new();

    public ExplorerOps(ExplorerPolicy policy, IRecycleBin bin, string folder, Func<string, bool>? inUse = null,
        Action<string, string, string?, string>? projectRecord = null, TimeProvider? clock = null)
    {
        _policy = policy;
        _bin = bin;
        _log = Path.Combine(folder, "operations.jsonl");
        _inUse = inUse ?? (_ => false);
        _project = projectRecord;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>Whether an item can be moved to the folder without copying it (tests pretend another drive).</summary>
    internal Func<string, string, bool> SameDrive { get; init; } = (a, b) =>
        string.Equals(Path.GetPathRoot(a), Path.GetPathRoot(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>S6.28 (P4 A): the project's record of a change: (action, path, target, result, SHA-256, what 復原 turned back).
    /// Also 略過. VW0a (W8 A): 刪除 too.</summary>
    internal Action<string, string, string?, string, string?, string?>? ProjectRecord { get; init; }

    /// <summary>VW0a (W8 A): these changes turn an earlier one back (復原, 取消復原): the project's record says restore, and
    /// what was done ("rename", "move", "delete"). operations.jsonl keeps what was done, as before.</summary>
    public bool Restoring { get; set; }

    /// <summary>VW0a (W7 A): where the change was made: "explorer" or "canvas" (<see cref="LeafFileChanges"/>).</summary>
    public string By { get; init; } = LeafFileChanges.ByExplorer;

    /// <summary>Called with a finished copy before it is compared (tests spoil it there).</summary>
    internal Action<string>? Copied { get; init; }

    public string LogPath => _log;
    public ExplorerPolicy Policy => _policy;

    // ------------------------------------------------------------------ 新資料夾, 改名

    public ExplorerOpResult CreateFolder(string parent, string name)
    {
        string target = Path.Combine(parent, name ?? "");
        var r = Check(parent) ?? (!ExplorerKinds.IsFileName(name) ? Fail(target, ExplorerCodes.NameInvalid)
            : Taken(target) ? Fail(target, ExplorerCodes.FileExists) : null);
        if (r is null)
        {
            try
            {
                Directory.CreateDirectory(target);
                r = new ExplorerOpResult(target, "done", target);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { r = Fail(target, "CANNOT_WRITE"); }
        }
        return Log("mkdir", r);
    }

    /// <summary>S6.83e (Q2 A): a new file with <paramref name="content"/>; never over one that is there.</summary>
    public ExplorerOpResult CreateFile(string parent, string name, byte[] content)
    {
        string target = Path.Combine(parent, name ?? "");
        var r = Check(parent) ?? (!ExplorerKinds.IsFileName(name) ? Fail(target, ExplorerCodes.NameInvalid)
            : Taken(target) ? Fail(target, ExplorerCodes.FileExists) : null);
        if (r is null)
        {
            try
            {
                using (var f = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None)) f.Write(content);
                r = new ExplorerOpResult(target, "done", target);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { r = Fail(target, e is IOException && Taken(target) ? ExplorerCodes.FileExists : "CANNOT_WRITE"); }          // made meanwhile: not ours
        }
        return Log("newfile", r);
    }

    public ExplorerOpResult Rename(ExplorerItem item, string newName)
    {
        string parent = Path.GetDirectoryName(item.FullPath) ?? item.FullPath;
        string target = Path.Combine(parent, newName ?? "");
        bool caseOnly = string.Equals(target, item.FullPath, StringComparison.OrdinalIgnoreCase);
        var r = Check(parent) ?? Guard(item) ?? (!ExplorerKinds.IsFileName(newName) ? Fail(item.FullPath, ExplorerCodes.NameInvalid) : Unchanged(item))
            ?? (string.Equals(target, item.FullPath, StringComparison.Ordinal) ? new ExplorerOpResult(item.FullPath, "skipped", target)
            : _inUse(item.FullPath) ? Fail(item.FullPath, ExplorerCodes.SourceInUse)
            : !caseOnly && Taken(target) ? Fail(item.FullPath, ExplorerCodes.FileExists) : null);
        if (r is null)
        {
            try
            {
                if (item.IsFolder) Directory.Move(item.FullPath, target);
                else File.Move(item.FullPath, target, overwrite: false);
                r = new ExplorerOpResult(item.FullPath, "done", target);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { r = Fail(item.FullPath, "CANNOT_WRITE"); }
        }
        return Log("rename", r);
    }

    // ------------------------------------------------------------------ 複製, 搬移

    public IReadOnlyList<ExplorerOpResult> Copy(IReadOnlyList<ExplorerItem> items, string targetFolder, ExplorerConflict onConflict, CancellationToken cancel = default) =>
        items.Select(i => cancel.IsCancellationRequested ? Log("copy", Fail(i.FullPath, "CANCELLED")) : Log("copy", CopyOne(i, targetFolder, onConflict, cancel))).ToList();

    public IReadOnlyList<ExplorerOpResult> Move(IReadOnlyList<ExplorerItem> items, string targetFolder, ExplorerConflict onConflict, CancellationToken cancel = default) =>
        items.Select(i => cancel.IsCancellationRequested ? Log("move", Fail(i.FullPath, "CANCELLED")) : Log("move", MoveOne(i, targetFolder, onConflict, cancel))).ToList();

    private ExplorerOpResult CopyOne(ExplorerItem item, string folder, ExplorerConflict onConflict, CancellationToken cancel)
    {
        if (Check(folder) is { } no) return no with { Source = item.FullPath };
        // a whole drive has no name of its own: the copy would land beside it, not in the folder (S6.23)
        if (ExplorerPaths.Parent(item.FullPath) is null) return Fail(item.FullPath, "WHOLE_DRIVE");
        if (Unchanged(item) is { } changed) return changed;
        if (item.IsLink) return new ExplorerOpResult(item.FullPath, "skipped", null, "LINK", 1);
        if (item.IsFolder && ExplorerPaths.Within(folder, item.FullPath)) return Fail(item.FullPath, "INTO_ITSELF");
        bool sameFolder = SameFolder(Path.GetDirectoryName(item.FullPath) ?? "", folder);
        var name = TargetName(item, folder, sameFolder ? ExplorerConflict.KeepBoth : onConflict);
        if (name.Result is { } stop) return stop;
        return PlaceCopy(item, folder, name.Name!, name.Replace, cancel);
    }

    private ExplorerOpResult MoveOne(ExplorerItem item, string folder, ExplorerConflict onConflict, CancellationToken cancel)
    {
        string parent = Path.GetDirectoryName(item.FullPath) ?? item.FullPath;
        if (Check(parent) is { } noSource) return noSource with { Source = item.FullPath };
        if (Check(folder) is { } no) return no with { Source = item.FullPath };
        if (Guard(item) is { } guarded) return guarded;
        if (Unchanged(item) is { } changed) return changed;
        if (item.IsLink) return new ExplorerOpResult(item.FullPath, "skipped", null, "LINK", 1);
        if (_inUse(item.FullPath)) return Fail(item.FullPath, ExplorerCodes.SourceInUse);
        if (SameFolder(parent, folder)) return new ExplorerOpResult(item.FullPath, "skipped", item.FullPath, "SAME_FOLDER");
        if (item.IsFolder && ExplorerPaths.Within(folder, item.FullPath)) return Fail(item.FullPath, "INTO_ITSELF");
        bool sameDrive = SameDrive(item.FullPath, folder);
        if (!sameDrive && !_bin.Available(item.FullPath)) return Fail(item.FullPath, "NO_RECYCLE_BIN");
        var name = TargetName(item, folder, onConflict);
        if (name.Result is { } stop) return stop;
        if (!sameDrive)
        {
            // Another drive: copy (links not followed), then the original goes to the 資源回收筒 (never deleted for good).
            var copied = PlaceCopy(item, folder, name.Name!, name.Replace, cancel);
            if (!copied.Ok) return copied;
            return _bin.Recycle(item.FullPath) is { } why ? copied with { Outcome = "failed", Code = "COPIED_NOT_REMOVED:" + why } : copied;
        }
        string target = Path.Combine(folder, name.Name!);
        if (name.Replace) return MoveReplacing(item, folder, target, cancel);
        try
        {
            Shift(item.FullPath, target, item.IsFolder);
            return new ExplorerOpResult(item.FullPath, "done", target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Fail(item.FullPath, Why(e)); }
    }

    // ------------------------------------------------------------------ 取代 (S6.25, C1 and C2 A; ADR-0042)

    /// <summary>Copies the item under a temporary name in the folder; only a whole copy gets the real name. 取代: the one
    /// that was there goes to the 資源回收筒 only after the copy is whole; when that does not work, the copy is taken away
    /// and the old one is still there.</summary>
    private ExplorerOpResult PlaceCopy(ExplorerItem item, string folder, string name, bool replace, CancellationToken cancel)
    {
        string target = Path.Combine(folder, name);
        string temp = Path.Combine(folder, item.IsFolder || replace ? HoldName(name) : ".leaf-" + Guid.NewGuid().ToString("N") + ".tmp");
        var copy = item.IsFolder ? new ExplorerFolderCopy(temp) : null;
        string? sha = null;
        ExplorerOpResult Undo(string code) =>
            (copy is null ? RemoveFile(temp) : copy.Remove()) ? Fail(item.FullPath, code) : new ExplorerOpResult(item.FullPath, "failed", temp, "COPY_LEFT:" + Path.GetFileName(temp));
        try
        {
            if (copy is not null) copy.Copy(item.FullPath, cancel);
            else
            {
                File.Copy(item.FullPath, temp, overwrite: false);
                File.SetAttributes(temp, File.GetAttributes(temp) & ~FileAttributes.ReadOnly);
            }
            cancel.ThrowIfCancellationRequested();
            Copied?.Invoke(temp);
            // S6.28 (P4 A): in a project folder the copy must be the same as the original
            if (_policy.IsProject(folder))
            {
                foreach (var (from, to) in copy?.Files ?? [(item.FullPath, temp)])
                {
                    string read = Hash(from, cancel);
                    if (read != Hash(to, cancel)) return Undo(ExplorerCodes.HashMismatch);
                    if (copy is null) sha = read;
                }
                if (copy is null && Unchanged(item) is { } changed) return Undo(changed.Code!);
            }
        }
        catch (OperationCanceledException) { return Undo("CANCELLED"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Undo(Why(e)); }
        int links = copy?.Links ?? 0;
        if (replace)
        {
            if (RecycleOld(item, target) is { } no) return Undo(no);
            return Finish(item, temp, folder, target) with { LinksSkipped = links, Sha256 = sha };
        }
        return ShiftPatiently(temp, target, item.IsFolder) is { } why ? Undo(why) : new ExplorerOpResult(item.FullPath, "done", target, null, links, sha);
    }

    private static string Hash(string path, CancellationToken cancel)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 16];
        for (int n; (n = file.Read(buffer, 0, buffer.Length)) > 0;)
        {
            cancel.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, n);
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>取代 within a drive: the item is moved to a temporary name next to the old one, the old one goes to the
    /// 資源回收筒, then the item gets the real name. When the old one cannot go, the item goes back to where it was.</summary>
    private ExplorerOpResult MoveReplacing(ExplorerItem item, string folder, string target, CancellationToken cancel)
    {
        string temp = Path.Combine(folder, HoldName(item.Name));
        if (cancel.IsCancellationRequested) return Fail(item.FullPath, "CANCELLED");
        try { Shift(item.FullPath, temp, item.IsFolder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Fail(item.FullPath, Why(e)); }
        if (RecycleOld(item, target) is not { } no) return Finish(item, temp, folder, target);
        if (ShiftPatiently(temp, item.FullPath, item.IsFolder) is null) return Fail(item.FullPath, no);
        string kept = KeepAside(item, temp, folder);
        return new ExplorerOpResult(item.FullPath, "failed", kept, "NOT_PUT_BACK:" + Path.GetFileName(kept));
    }

    /// <summary>The old one is in the 資源回收筒: the new one gets its name. When that does not work it is kept as
    /// 「名稱 (2)」 (or, at worst, under its temporary name) and the result says so.</summary>
    private static ExplorerOpResult Finish(ExplorerItem item, string temp, string folder, string target)
    {
        if (ShiftPatiently(temp, target, item.IsFolder) is null) return new ExplorerOpResult(item.FullPath, "done", target);
        string kept = KeepAside(item, temp, folder);
        return new ExplorerOpResult(item.FullPath, "failed", kept, "REPLACED_OTHER_NAME:" + Path.GetFileName(kept));
    }

    private static string KeepAside(ExplorerItem item, string temp, string folder) =>
        FreeName(item, folder) is { } free && ShiftPatiently(temp, Path.Combine(folder, free), item.IsFolder) is null ? Path.Combine(folder, free) : temp;

    /// <summary>Sends the old one to the 資源回收筒, after checking it again (a copy can take long). Null when it is gone
    /// from its place, whatever Windows answered; else the code, and it is still there.</summary>
    private string? RecycleOld(ExplorerItem item, string target)
    {
        if (!Taken(target)) return null;
        if (MayReplace(item, target) is { } no) return no.Code;
        string? why = _bin.Recycle(target);
        return why is null || !Taken(target) ? null : why == "cancelled" ? "CANCELLED" : "RECYCLE_FAILED";
    }

    private ExplorerOpResult? MayReplace(ExplorerItem item, string target) =>
        _policy.IsProtectedItem(target) ? Fail(item.FullPath, "BLOCKED")
        : _policy.HoldsReadOnly(target) ? Fail(item.FullPath, "NOT_ALLOWED")
        : _inUse(target) ? Fail(item.FullPath, ExplorerCodes.SourceInUse)
        : !_bin.Available(target) ? Fail(item.FullPath, "NO_RECYCLE_BIN") : null;

    /// <summary>A temporary name that still shows whose it is. Not the pattern Leaf.Workspace hides and cleans up
    /// (FileOps.IsTempName): what has this name may be the person's only copy.</summary>
    private static string HoldName(string name) =>
        ".leaf-" + Guid.NewGuid().ToString("N") + "-" + (name.Length <= 80 ? name : name[..40] + name[^40..]);

    private static void Shift(string from, string to, bool folder)
    {
        if (folder) Directory.Move(from, to);
        else File.Move(from, to, overwrite: false);
    }

    /// <summary>Moves; a virus scanner or the search indexer may hold something just copied for a moment, so it tries for
    /// about two seconds. Null when done, else the code.</summary>
    private static string? ShiftPatiently(string from, string to, bool folder)
    {
        for (int n = 0; ; n++)
        {
            try
            {
                Shift(from, to, folder);
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (Taken(to)) return ExplorerCodes.FileExists;
                if (n == 10) return Why(e);
                Thread.Sleep(200);
            }
        }
    }

    /// <summary>NO_SPACE when the disk is full, else CANNOT_WRITE.</summary>
    internal static string Why(Exception e) => e is IOException && (e.HResult & 0xFFFF) is 0x70 or 0x27 ? "NO_SPACE" : "CANNOT_WRITE";

    // ------------------------------------------------------------------ 刪除 (to the 資源回收筒)

    public IReadOnlyList<ExplorerOpResult> Delete(IReadOnlyList<ExplorerItem> items) => items.Select(item =>
    {
        string parent = Path.GetDirectoryName(item.FullPath) ?? item.FullPath;
        var r = Check(parent) ?? Guard(item) ?? Unchanged(item)
            ?? (_inUse(item.FullPath) ? Fail(item.FullPath, ExplorerCodes.SourceInUse)
            : !_bin.Available(item.FullPath) ? Fail(item.FullPath, "NO_RECYCLE_BIN") : null);
        if (r is null)
            r = _bin.Recycle(item.FullPath) is { } why ? Fail(item.FullPath, why == "cancelled" ? "CANCELLED" : "RECYCLE_FAILED")
                : new ExplorerOpResult(item.FullPath, "done");
        return Log("delete", r);
    }).ToList();

    // ------------------------------------------------------------------ checks

    /// <summary>Null when <paramref name="folder"/> allows changes; else NOT_ALLOWED (look only) or BLOCKED.</summary>
    private ExplorerOpResult? Check(string folder) => _policy.Access(folder) switch
    {
        FolderAccess.Blocked => Fail(folder, "BLOCKED"),
        FolderAccess.ReadOnly => Fail(folder, "NOT_ALLOWED"),
        _ => ExplorerPaths.ThroughLink(folder) ? Fail(folder, "LINK") : null,
    };

    /// <summary>BLOCKED when the item itself must not be changed (a blocked folder, or one holding a blocked folder);
    /// NOT_ALLOWED when it holds a folder of the open project that can only be looked at (S6.28).</summary>
    private ExplorerOpResult? Guard(ExplorerItem item) => _policy.IsProtectedItem(item.FullPath) ? Fail(item.FullPath, "BLOCKED")
        : _policy.HoldsReadOnly(item.FullPath) ? Fail(item.FullPath, "NOT_ALLOWED") : null;

    private static bool SameFolder(string a, string b) =>
        string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>FILE_CHANGED when the file's size or time is not what was listed (another program changed it); NOT_FOUND
    /// when it is gone.</summary>
    private static ExplorerOpResult? Unchanged(ExplorerItem item)
    {
        if (item.IsFolder) return Directory.Exists(item.FullPath) ? null : Fail(item.FullPath, "NOT_FOUND");
        var f = new FileInfo(item.FullPath);
        if (!f.Exists) return Fail(item.FullPath, "NOT_FOUND");
        return f.Length != item.Length || f.LastWriteTimeUtc != item.ModifiedUtc ? Fail(item.FullPath, ExplorerCodes.FileChanged) : null;
    }

    /// <summary>The name to use in the folder, or the result that stops here. Replace: the name is taken and may be replaced
    /// (nothing is recycled yet).</summary>
    private (string? Name, ExplorerOpResult? Result, bool Replace) TargetName(ExplorerItem item, string folder, ExplorerConflict onConflict)
    {
        string name = item.Name;
        string target = Path.Combine(folder, name);
        if (!Taken(target)) return (name, null, false);
        switch (onConflict)
        {
            case ExplorerConflict.Ask: return (null, new ExplorerOpResult(item.FullPath, "exists", target, ExplorerCodes.FileExists), false);
            case ExplorerConflict.Skip: return (null, new ExplorerOpResult(item.FullPath, "skipped", target, ExplorerCodes.FileExists), false);
            case ExplorerConflict.Replace:
                if (string.Equals(target, item.FullPath, StringComparison.OrdinalIgnoreCase)) return (null, new ExplorerOpResult(item.FullPath, "skipped", target, "SAME_ITEM"), false);
                // the folder to replace holds the source: recycling it would take the source along
                if (ExplorerPaths.Within(item.FullPath, target)) return (null, Fail(item.FullPath, "INTO_ITSELF"), false);
                return MayReplace(item, target) is { } no ? (null, no, false) : (name, null, true);
            default:
                return FreeName(item, folder) is { } free ? (free, null, false) : (null, Fail(item.FullPath, ExplorerCodes.FileExists), false);
        }
    }

    /// <summary>「名稱 (2)」, 「名稱 (3)」…: the first that is free.</summary>
    private static string? FreeName(ExplorerItem item, string folder)
    {
        string stem = item.IsFolder ? item.Name : Path.GetFileNameWithoutExtension(item.Name), ext = item.IsFolder ? "" : Path.GetExtension(item.Name);
        for (int n = 2; n < 10_000; n++)
        {
            string candidate = stem + " (" + n.ToString(CultureInfo.InvariantCulture) + ")" + ext;
            if (!Taken(Path.Combine(folder, candidate))) return candidate;
        }
        return null;
    }

    private static bool Taken(string full) => File.Exists(full) || Directory.Exists(full);

    /// <summary>Takes away the copy of one file that was not finished. True when it is gone.</summary>
    private static bool RemoveFile(string temp)
    {
        try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return !File.Exists(temp);
    }

    private static ExplorerOpResult Fail(string path, string code) => new(path, "failed", null, code);

    private ExplorerOpResult Log(string op, ExplorerOpResult r)
    {
        string result = r.Ok ? "ok" : r.Outcome == "failed" ? r.Code ?? "failed" : r.Outcome;
        var line = new JsonObject
        {
            ["at"] = _clock.GetUtcNow().UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
            ["op"] = op,
            ["path"] = r.Source,
            ["target"] = r.Target,
            ["result"] = result,
        };
        if (r.LinksSkipped > 0) line["links_skipped"] = r.LinksSkipped;
        if (By != LeafFileChanges.ByExplorer) line["by"] = By;          // VW0a (W7 A): the 檔案總管's lines stay as they were
        try
        {
            lock (LogGate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_log)!);
                File.AppendAllText(_log, line.ToJsonString() + "\n");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (op != "delete" && r.Outcome is "done" or "failed")
        {
            try { _project?.Invoke(op, r.Source, r.Target, result); }
            catch (Exception e) when (e is IOException or InvalidOperationException) { }
        }
        // S6.28 (P4 A): 略過 is in the project's record too
        if (r.Outcome is "done" or "failed" || r.Outcome == "skipped" && r.Code == ExplorerCodes.FileExists)
        {
            try { ProjectRecord?.Invoke(Restoring ? "restore" : op, r.Source, r.Target, result, r.Sha256, Restoring ? op : null); }
            catch (Exception e) when (e is IOException or InvalidOperationException) { }
        }
        return r;
    }

    private const long MaxLogRead = 2L << 20;

    /// <summary>S6.28 (P5 A): the last <paramref name="max"/> deletes inside <paramref name="folders"/>, newest first, read
    /// from the end of operations.jsonl (a line that cannot be read is left out).</summary>
    public static IReadOnlyList<(DateTimeOffset At, string Path, string Result)> Deletes(string log, IReadOnlyList<string> folders, int max)
    {
        var list = new List<(DateTimeOffset, string, string)>();
        try
        {
            if (!File.Exists(log) || folders.Count == 0) return list;
            string text;
            using (var f = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                f.Seek(-Math.Min(f.Length, MaxLogRead), SeekOrigin.End);
                using var reader = new StreamReader(f);
                text = reader.ReadToEnd();
            }
            var lines = text.Split('\n');
            for (int i = lines.Length - 1; i >= 0 && list.Count < max; i--)
            {
                if (!lines[i].Contains("\"delete\"", StringComparison.Ordinal)) continue;
                try
                {
                    if (JsonNode.Parse(lines[i]) is JsonObject o && (string?)o["op"] == "delete" && (string?)o["path"] is { } path && (string?)o["result"] is { } result
                        && DateTimeOffset.TryParse((string?)o["at"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
                        && folders.Any(x => ExplorerPaths.Within(path, x))) list.Add((at, path, result));
                }
                catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return list;
    }
}
