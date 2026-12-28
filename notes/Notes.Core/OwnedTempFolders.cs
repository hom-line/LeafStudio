using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace DuplexScanPDF.Notes;

/// <summary>Identifies Leaf's temporary work directories by their creating process.</summary>
public static class OwnedTempFolders
{
    public static string NewPath(string root, string prefix = "") =>
        Path.Combine(root, FormattableString.Invariant($"{prefix}{Environment.ProcessId}-{Guid.NewGuid():N}"));

    public static void Clean(string root, string prefix = "")
    {
        try
        {
            var directory = new DirectoryInfo(root);
            // Check from the drive down before enumerating any descendants.
            if (!PlainDirectory(directory)) return;
            foreach (var folder in directory.EnumerateDirectories())
            {
                try
                {
                    if (IsReparsePoint(folder) || !TryOwner(folder.Name, prefix, out int pid)) continue;
                    if (!OwnerHasExited(pid) || ContainsLink(folder)) continue;
                    folder.Delete(recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static bool PlainDirectory(DirectoryInfo directory) =>
        (directory.Parent is not { } parent || PlainDirectory(parent)) &&
        directory.Exists && !IsReparsePoint(directory);

    private static bool IsReparsePoint(FileSystemInfo entry) =>
        (entry.Attributes & FileAttributes.ReparsePoint) != 0;

    private static bool TryOwner(string name, string prefix, out int pid)
    {
        pid = 0;
        if (!name.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var rest = name.AsSpan(prefix.Length);
        int separator = rest.IndexOf('-');
        return separator > 0 && rest[0] is >= '1' and <= '9' &&
            int.TryParse(rest[..separator], NumberStyles.None, CultureInfo.InvariantCulture, out pid) &&
            Guid.TryParseExact(rest[(separator + 1)..], "N", out var id) &&
            rest[(separator + 1)..].SequenceEqual(id.ToString("N"));
    }

    private static bool OwnerHasExited(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (process.HasExited) return true;
            using var leaf = Process.GetCurrentProcess();
            return !string.Equals(process.ProcessName, leaf.ProcessName, StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException) { return true; }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { return false; }
    }

    private static bool ContainsLink(DirectoryInfo folder)
    {
        var pending = new Stack<DirectoryInfo>();
        pending.Push(folder);
        while (pending.TryPop(out var current))
        {
            if (IsReparsePoint(current)) return true;
            foreach (var entry in current.EnumerateFileSystemInfos())
            {
                if (IsReparsePoint(entry)) return true;
                if (entry is DirectoryInfo child) pending.Push(child);
            }
        }
        return false;
    }
}
