using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Leaf.Workspace;

/// <summary>VW0a (W2 A): what Windows says a file or folder is, whatever it is called now: the drive's serial number and the
/// NTFS file number. They stay through 改名 and 搬移 on the same drive. Null where there are none (FAT memory sticks, some
/// network drives) or the item cannot be opened; a file that is only online is never opened (that could download it).</summary>
public static class FileIdentity
{
    public sealed record Id(string Volume, string Index);

    /// <summary>Tests: what Windows would say (null: no file numbers, as on a FAT memory stick).</summary>
    internal static Func<string, Id?>? Pretend { get; set; }
    /// <summary>Tests: where <see cref="Find"/> would find a file again (null: not found).</summary>
    internal static Func<string, Id, string?>? PretendFind { get; set; }

    public static Id? Of(string fullPath)
    {
        if (Pretend is { } pretend) return pretend(fullPath);
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var attributes = File.GetAttributes(fullPath);
            if ((attributes & (FileAttributes.Offline | (FileAttributes)0x400000 /* RECALL_ON_DATA_ACCESS */ | (FileAttributes)0x40000 /* RECALL_ON_OPEN */)) != 0)
                return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
        using var handle = CreateFile(fullPath, 0, ShareAll, 0, OpenExisting, BackupSemantics | OpenReparsePoint, 0);
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info)) return null;
        ulong index = ((ulong)info.IndexHigh << 32) | info.IndexLow;
        if (index == 0 || info.VolumeSerial == 0) return null;
        return new Id(info.VolumeSerial.ToString("X8", System.Globalization.CultureInfo.InvariantCulture),
            index.ToString("X16", System.Globalization.CultureInfo.InvariantCulture));
    }

    private const uint ShareAll = 0x7, OpenExisting = 3, BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;

    // BY_HANDLE_FILE_INFORMATION: its FILETIMEs are two DWORDs, so 4-byte packing (without it .NET pads before the first one)
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct FileInformation
    {
        public uint Attributes;
        public long Created, Accessed, Written;
        public uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, nint security, uint creation, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation info);

    /// <summary>VW2b (D14 A): where the file or folder Windows calls <paramref name="id"/> is now, looked for on the drive of
    /// <paramref name="onDrive"/> only (改名 and 搬移 keep the number on the same drive). Null: not there, another drive, no
    /// file numbers there, or it cannot be opened. Nothing is read from it; an online-only file is not opened.</summary>
    public static string? Find(string onDrive, Id id)
    {
        if (PretendFind is { } pretend) return pretend(onDrive, id);
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            if (Path.GetPathRoot(Path.GetFullPath(onDrive)) is not { Length: > 0 } root || root.StartsWith(@"\\", StringComparison.Ordinal)) return null;
            if (Of(root) is not { } drive || drive.Volume != id.Volume) return null;
            if (!ulong.TryParse(id.Index, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out ulong index)) return null;
            using var volume = CreateFile(root, 0, ShareAll, 0, OpenExisting, BackupSemantics, 0);
            if (volume.IsInvalid) return null;
            var descriptor = new FileIdDescriptor { Size = (uint)Marshal.SizeOf<FileIdDescriptor>(), Type = 0, FileId = (long)index };
            using var handle = OpenFileById(volume, ref descriptor, 0, ShareAll, 0, BackupSemantics | OpenReparsePoint);
            if (handle.IsInvalid) return null;
            var buffer = new char[32_768];
            uint length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Length, 0);
            if (length == 0 || length >= buffer.Length) return null;
            string path = new(buffer, 0, (int)length);
            if (path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return null;
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path[4..];
            return Of(path) == id ? path : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    // FILE_ID_DESCRIPTOR: the file number is a union of 16 bytes (FileIdType uses the first 8)
    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdDescriptor
    {
        public uint Size;
        public int Type;
        public long FileId;
        public long Rest;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle OpenFileById(SafeFileHandle volumeHint, ref FileIdDescriptor id, uint access, uint share, nint security, uint flags);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, [Out] char[] path, uint length, uint flags);
}
