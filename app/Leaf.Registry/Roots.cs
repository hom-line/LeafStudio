using Leaf.Contracts;

namespace Leaf.Registry;

/// <summary>S6.2 Y7 A (ADR-0007): may a folder be a project folder? It runs when a folder is registered and again each
/// time one is used (V5.5 section 3.3: not only once when it is added). It only looks: it never creates, copies, moves
/// or deletes anything, and never lists what is inside the folder.</summary>
internal static class Roots
{
    public const int MaxPath = 1024;

    /// <summary>The normalized full path, or ROOT_INVALID (relative, network or device path, missing, not a folder, a
    /// network drive) or ROOT_REPARSE_POINT (the folder or any folder above it is a symbolic link or junction).</summary>
    public static Result<string> Check(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > MaxPath || path.Any(char.IsControl))
            return Result<string>.Fail(LeafErrors.RootInvalid, "empty_or_too_long");
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
            return Result<string>.Fail(LeafErrors.RootInvalid, "network_or_device_path");
        if (!Path.IsPathFullyQualified(path))
            return Result<string>.Fail(LeafErrors.RootInvalid, "not_a_full_path");
        if (path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || path.IndexOf(':', 2) >= 0)
            return Result<string>.Fail(LeafErrors.RootInvalid, "bad_characters");
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Result<string>.Fail(LeafErrors.RootInvalid, "not_a_full_path");
        }
        string? driveRoot = Path.GetPathRoot(full);
        if (driveRoot is null || driveRoot.Length != 3 || driveRoot[1] != ':')
            return Result<string>.Fail(LeafErrors.RootInvalid, "not_a_drive_path");
        if (full.Length > driveRoot.Length) full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        try
        {
            var drive = new DriveInfo(driveRoot);
            if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable))
                return Result<string>.Fail(LeafErrors.RootInvalid, "not_a_local_drive");
            if (File.Exists(full) || !Directory.Exists(full))
                return Result<string>.Fail(LeafErrors.RootInvalid, "not_a_folder");
            for (var dir = new DirectoryInfo(full); dir is not null; dir = dir.Parent)
            {
                if (dir.Parent is null) break;                       // the drive root itself
                if ((dir.Attributes & FileAttributes.ReparsePoint) != 0 || dir.LinkTarget is not null)
                    return Result<string>.Fail(LeafErrors.RootReparsePoint, dir.FullName == full ? "folder" : "folder_above");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Result<string>.Fail(LeafErrors.RootInvalid, "cannot_check");
        }
        return Result<string>.Success(full);
    }
}
