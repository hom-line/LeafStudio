using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Leaf.Bridge;

/// <summary>S6.82 (Codex review): the name the disk itself gives a path, as Windows resolves it: long names (not 8.3 names such as
/// ENV~1), no trailing dots or spaces, the real case, through any link. Only attributes are opened (nothing is read or changed).</summary>
[SupportedOSPlatform("windows")]
internal static class AiRealPath
{
    private const uint ReadAttributes = 0x80, ShareAll = 7, OpenExisting = 3, BackupSemantics = 0x02000000;

    /// <summary>The path's real name, or null when it is not there, cannot be opened, or is a network place.</summary>
    public static string? Of(string path)
    {
        using var handle = Native.CreateFileW(path, ReadAttributes, ShareAll, 0, OpenExisting, BackupSemantics, 0);
        return handle.IsInvalid ? null : Of(handle);
    }

    /// <summary>The real name of what an open handle points at (a file opened for reading: checked after it is open).</summary>
    public static string? Of(SafeFileHandle handle)
    {
        var buffer = new char[1024];
        uint n = Native.GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
        if (n >= buffer.Length)
        {
            buffer = new char[n + 1];
            n = Native.GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
            if (n >= buffer.Length) return null;
        }
        if (n == 0) return null;
        string s = new(buffer, 0, (int)n);
        if (s.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return null;          // a network place: never
        return s.StartsWith(@"\\?\", StringComparison.Ordinal) ? s[4..] : null;
    }

    private static class Native
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, [Out] char[] buffer, uint size, uint flags);
    }
}
