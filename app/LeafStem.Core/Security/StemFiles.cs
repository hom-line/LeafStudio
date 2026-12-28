using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace LeafStem.Core.Security;

/// <summary>S6.60 (F3, F4 A): how LeafStem.* writes its own data and temporary files: only inside a folder that was passed in
/// (there is no default folder), whole or not at all. The person's own files are written by HumanWorkspaceFileService only;
/// test ST6 holds the list of source files that may write.</summary>
public static class StemFiles
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>A folder or file path that must be given: full, or this throws.</summary>
    public static string Given(string? path, string name)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new ArgumentException("A full path must be passed in; there is no default folder.", name);
        return Path.GetFullPath(path);
    }

    /// <summary>Writes text into a file directly or further down in <paramref name="folder"/>.</summary>
    public static void Write(string folder, string file, string text) => Write(folder, file, Utf8.GetBytes(text));

    public static void Write(string folder, string file, byte[] bytes)
    {
        string full = Path.GetFullPath(file);
        if (!Inside(full, folder) || !ReallyInside(full, folder)) throw new SourceReadOnlyViolationException(full);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        string beside = full + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            File.WriteAllBytes(beside, bytes);
            File.Move(beside, full, overwrite: true);
        }
        catch
        {
            try { File.Delete(beside); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>Is the place the path leads to the folder itself or in it? Both are resolved to the names as they are on the disk and
    /// compared with case: a Windows folder can be set to tell "Work" from "work".</summary>
    public static bool ReallyInside(string path, string folder) => InsideReal(RealPath(path), RealPath(folder));

    /// <summary>The same for two paths that <see cref="RealPath"/> has given.</summary>
    public static bool InsideReal(string real, string realFolder)
    {
        string root = Path.TrimEndingDirectorySeparator(realFolder), full = Path.TrimEndingDirectorySeparator(real);
        return full.Equals(root, StringComparison.Ordinal)
            || full.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    /// <summary>Opens a folder that <see cref="RealPath"/> has given, so that until this is disposed neither it nor a folder above it
    /// can be renamed, deleted or turned into a link. Throws when it is no longer that folder.</summary>
    public static SafeFileHandle Hold(string realFolder)
    {
        var handle = CreateFileW(realFolder, ListFolder, FileShare.ReadWrite, 0, FileMode.Open, BackupSemantics, 0);
        if (handle.IsInvalid) throw new IOException("Cannot open " + realFolder, new Win32Exception(Marshal.GetLastPInvokeError()));
        if (Path.TrimEndingDirectorySeparator(RealPath(realFolder)).Equals(Path.TrimEndingDirectorySeparator(realFolder), StringComparison.Ordinal)) return handle;
        handle.Dispose();
        throw new UnauthorizedAccessException("The folder now leads to another place: " + realFolder);
    }

    /// <summary>Is the path the folder itself or in it? Compares the text only; see <see cref="ReallyInside"/>.</summary>
    public static bool Inside(string path, string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return false;
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return full.Equals(root, StringComparison.OrdinalIgnoreCase)
            || full.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Where the path really is: links, junctions, short names and substituted drives resolved. What does not exist yet
    /// is added to the real place of the nearest folder that does. Throws when Windows cannot say.</summary>
    public static string RealPath(string path)
    {
        string full = Path.GetFullPath(path), rest = "";
        while (!Exists(full))
        {
            string? parent = Path.GetDirectoryName(full);
            if (parent is null) throw new DirectoryNotFoundException(path);
            rest = Path.Combine(Path.GetFileName(full), rest);
            full = parent;
        }
        using var handle = CreateFileW(full, 0, FileShare.ReadWrite | FileShare.Delete, 0, FileMode.Open, BackupSemantics, 0);
        if (handle.IsInvalid) throw new IOException("Cannot resolve " + full, new Win32Exception(Marshal.GetLastPInvokeError()));
        var name = new char[512];
        uint n = GetFinalPathNameByHandleW(handle, name, (uint)name.Length, 0);
        if (n > name.Length)
        {
            name = new char[n];
            n = GetFinalPathNameByHandleW(handle, name, n, 0);
        }
        if (n == 0 || n > name.Length) throw new IOException("Cannot resolve " + full, new Win32Exception(Marshal.GetLastPInvokeError()));
        string real = new(name, 0, (int)n);
        real = real.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + real[8..]
            : real.StartsWith(@"\\?\", StringComparison.Ordinal) ? real[4..] : real;
        return rest.Length == 0 ? real : Path.Combine(real, rest);
    }

    /// <summary>A link whose target is gone exists too (File.Exists says no): resolving it then fails, as it should.</summary>
    private static bool Exists(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    private const uint BackupSemantics = 0x02000000;          // also opens folders
    private const uint ListFolder = 1;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share, nint security, FileMode mode, uint flags, nint template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] path, uint length, uint flags);
}
