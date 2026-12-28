using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.65 (codex665 #1, #3, #5, #7): a file only we write, rename or delete while it is open (others may read it), renamed through its own
/// handle: what was checked is what gets the name, whatever happens to the path.</summary>
internal static class OwnedFile
{
    private const uint Read = 0x80000000, Write = 0x40000000, Delete = 0x10000, ShareRead = 1, OpenAlways = 4, Overlapped = 0x40000000, ReparsePoint = 0x00200000;

    /// <summary>Opens or makes it. Throws <see cref="IOException"/>; a link, or a file that has another name too (a hard link), is refused.</summary>
    public static FileStream Open(string path)
    {
        var handle = CreateFile(path, Read | Write | Delete, ShareRead, 0, OpenAlways, Overlapped | ReparsePoint, 0);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw new IOException("open", unchecked((int)0x80070000) | error);
        }
        if (!GetFileInformationByHandle(handle, out var info) || info.Links != 1 || ((FileAttributes)info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
        {
            handle.Dispose();
            throw new IOException("link");
        }
        return new FileStream(handle, FileAccess.ReadWrite, 1 << 16, isAsync: true);
    }

    /// <summary>False when it could not be (a file of that name without <paramref name="replace"/>, or one in use).</summary>
    public static bool Rename(SafeFileHandle handle, string path, bool replace)
    {
        // FILE_RENAME_INFO: a flag, the root folder (none), the length of the name in bytes, the name
        byte[] name = Encoding.Unicode.GetBytes(path), info = new byte[2 * IntPtr.Size + 4 + name.Length + 2];
        info[0] = replace ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt32LittleEndian(info.AsSpan(2 * IntPtr.Size), name.Length);
        name.CopyTo(info, 2 * IntPtr.Size + 4);
        return SetFileInformationByHandle(handle, 3, info, (uint)info.Length);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes, Created0, Created1, Accessed0, Accessed1, Written0, Written1, Volume, Size1, Size0, Links, Index1, Index0;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, nint security, uint creation, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation info);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, byte[] info, uint size);
}
