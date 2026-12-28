using System.Runtime.InteropServices;
using System.Text;

namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>The files on the clipboard. <see cref="Cut"/>: the other program cut them. <see cref="Marker"/>: set when
/// the 檔案總管 put them there. <see cref="Sequence"/>: which clipboard content this was.</summary>
public sealed record ClipboardFiles(IReadOnlyList<string> Paths, bool Cut, string? Marker, uint Sequence);

/// <summary>S6.23 (H3 A): files on Windows' clipboard. Tests use a pretend one, never the person's.</summary>
public interface IFileClipboard
{
    /// <summary>The window that owns what is put on the clipboard.</summary>
    IntPtr Owner { get; set; }
    bool HasFiles { get; }
    /// <summary>The files there now (null: none). Looks at no file; call off the UI thread (another program may have to
    /// hand the list over first).</summary>
    ClipboardFiles? Read();
    /// <summary>Puts <paramref name="paths"/> there, always as a copy: Windows would move a cut file without asking
    /// whether it is a project's source. False when another program keeps the clipboard busy.</summary>
    Task<bool> Set(IReadOnlyList<string> paths, string marker);
    /// <summary>Empties the clipboard if it still is the content <paramref name="sequence"/>.</summary>
    Task Clear(uint sequence);
}

/// <summary>Windows' clipboard: CF_HDROP (the file list), "Preferred DropEffect" (copy or cut) and Leaf Studio's own
/// marker. Files that are not on a disk (inside a zip, an attachment in a mail) are not in CF_HDROP, so not offered.</summary>
public sealed class WindowsFileClipboard : IFileClipboard
{
    private const uint CfHdrop = 15, GmemMoveable = 2, EffectCopy = 1, EffectMove = 2;
    private const int Tries = 10, MaxMarker = 64;
    private static readonly uint EffectFormat = RegisterClipboardFormat("Preferred DropEffect");
    private static readonly uint MarkerFormat = RegisterClipboardFormat("LeafStudio.Explorer.Marker");

    public IntPtr Owner { get; set; }

    public bool HasFiles => IsClipboardFormatAvailable(CfHdrop);

    public ClipboardFiles? Read()
    {
        if (!HasFiles) return null;
        for (int i = 0; !OpenClipboard(IntPtr.Zero); i++)
        {
            if (i == Tries) return null;
            Thread.Sleep(20);
        }
        try
        {
            IntPtr drop = GetClipboardData(CfHdrop);
            if (drop == IntPtr.Zero) return null;
            var paths = new List<string>();
            uint count = DragQueryFile(drop, uint.MaxValue, null, 0);
            for (uint i = 0; i < count; i++)
            {
                var path = new char[DragQueryFile(drop, i, null, 0) + 1];
                uint n = DragQueryFile(drop, i, path, (uint)path.Length);
                if (n > 0) paths.Add(new string(path, 0, (int)n));
            }
            bool cut = Bytes(EffectFormat, 4) is { Length: 4 } e && (BitConverter.ToUInt32(e) & EffectMove) != 0 && (BitConverter.ToUInt32(e) & EffectCopy) == 0;
            string? marker = Bytes(MarkerFormat, MaxMarker) is { } m ? Encoding.ASCII.GetString(m).TrimEnd('\0') : null;
            return paths.Count == 0 ? null : new ClipboardFiles(paths, cut, marker, GetClipboardSequenceNumber());
        }
        finally { CloseClipboard(); }
    }

    public async Task<bool> Set(IReadOnlyList<string> paths, string marker)
    {
        if (!await Open()) return false;
        try
        {
            if (EmptyClipboard() && Put(CfHdrop, DropFiles(paths)) && Put(EffectFormat, BitConverter.GetBytes(EffectCopy))
                && Put(MarkerFormat, Encoding.ASCII.GetBytes(marker + "\0"))) return true;
            EmptyClipboard();          // not half of it
            return false;
        }
        finally { CloseClipboard(); }
    }

    public async Task Clear(uint sequence)
    {
        if (GetClipboardSequenceNumber() != sequence || !await Open()) return;
        try { if (GetClipboardSequenceNumber() == sequence) EmptyClipboard(); }
        finally { CloseClipboard(); }
    }

    /// <summary>The DROPFILES block: a 20-byte head (the list starts after it, Unicode), each path ended by a zero, one
    /// more zero at the end.</summary>
    internal static byte[] DropFiles(IReadOnlyList<string> paths)
    {
        byte[] list = Encoding.Unicode.GetBytes(string.Concat(paths.Select(p => p + "\0")) + "\0");
        var all = new byte[20 + list.Length];
        all[0] = 20;
        all[16] = 1;
        list.CopyTo(all, 20);
        return all;
    }

    /// <summary>Opens the clipboard, waiting a little when another program has it open.</summary>
    private async Task<bool> Open()
    {
        for (int i = 0; i < Tries; i++)
        {
            if (OpenClipboard(Owner)) return true;
            await Task.Delay(20);
        }
        return false;
    }

    private static bool Put(uint format, byte[] data)
    {
        IntPtr h = GlobalAlloc(GmemMoveable, (nuint)data.Length);
        if (h == IntPtr.Zero) return false;
        IntPtr p = GlobalLock(h);
        if (p != IntPtr.Zero)
        {
            Marshal.Copy(data, 0, p, data.Length);
            GlobalUnlock(h);
            if (SetClipboardData(format, h) != IntPtr.Zero) return true;   // Windows owns the block now
        }
        GlobalFree(h);
        return false;
    }

    private static byte[]? Bytes(uint format, int max)
    {
        IntPtr h = IsClipboardFormatAvailable(format) ? GetClipboardData(format) : IntPtr.Zero;
        if (h == IntPtr.Zero) return null;
        IntPtr p = GlobalLock(h);
        if (p == IntPtr.Zero) return null;
        try
        {
            var data = new byte[(int)Math.Min((nuint)max, GlobalSize(h))];
            Marshal.Copy(p, data, 0, data.Length);
            return data;
        }
        finally { GlobalUnlock(h); }
    }

    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll")] private static extern IntPtr SetClipboardData(uint format, IntPtr data);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterClipboardFormatW")] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "DragQueryFileW")] private static extern uint DragQueryFile(IntPtr drop, uint index, [Out] char[]? path, uint size);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr h);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr h);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GlobalUnlock(IntPtr h);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(IntPtr h);
}
