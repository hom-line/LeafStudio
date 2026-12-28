using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>S6.83f (F2 A): the small picture Windows shows for an extension, as in its own 新增 list. Asked by the
/// extension only (no file is opened); kept once made.</summary>
[SupportedOSPlatform("windows")]
public static class ExplorerIcons
{
    private const int Size = 16;
    private static readonly ConcurrentDictionary<string, IImage?> Made = new(StringComparer.OrdinalIgnoreCase);

    public static IImage? ForExtension(string extension) => Made.GetOrAdd(extension, Make);

    private static IImage? Make(string extension)
    {
        var info = new ShFileInfo();
        IntPtr ok = SHGetFileInfo(extension, FileAttributeNormal, ref info, (uint)Marshal.SizeOf<ShFileInfo>(), ShgfiIcon | ShgfiSmallIcon | ShgfiUseFileAttributes);
        if (ok == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;
        try { return Draw(info.hIcon); }
        catch (Exception e) when (e is ExternalException or InvalidOperationException or ArgumentException) { return null; }
        finally { DestroyIcon(info.hIcon); }
    }

    /// <summary>Draws the icon into a 32-bit picture and takes its pixels (BGRA, with its own transparency).</summary>
    private static WriteableBitmap? Draw(IntPtr icon)
    {
        IntPtr screen = GetDC(IntPtr.Zero), dc = CreateCompatibleDC(screen);
        var head = new BitmapInfoHeader { biSize = (uint)Marshal.SizeOf<BitmapInfoHeader>(), biWidth = Size, biHeight = -Size, biPlanes = 1, biBitCount = 32 };
        IntPtr bits, dib = CreateDIBSection(dc, ref head, 0, out bits, IntPtr.Zero, 0);
        try
        {
            if (dib == IntPtr.Zero || bits == IntPtr.Zero) return null;
            IntPtr old = SelectObject(dc, dib);
            bool drawn = DrawIconEx(dc, 0, 0, icon, Size, Size, 0, IntPtr.Zero, DiNormal);
            SelectObject(dc, old);
            if (!drawn) return null;
            var pixels = new byte[Size * Size * 4];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            // an icon without its own transparency leaves alpha at zero: then everything drawn is shown
            if (pixels.Where((_, i) => i % 4 == 3).All(a => a == 0))
                for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            var bmp = new WriteableBitmap(new PixelSize(Size, Size), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            using (var fb = bmp.Lock()) Marshal.Copy(pixels, 0, fb.Address, pixels.Length);
            return bmp;
        }
        finally
        {
            if (dib != IntPtr.Zero) DeleteObject(dib);
            DeleteDC(dc);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    private const uint FileAttributeNormal = 0x80, ShgfiIcon = 0x100, ShgfiSmallIcon = 0x1, ShgfiUseFileAttributes = 0x10, DiNormal = 3;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfo
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint biSize;
        public int biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHGetFileInfoW")]
    private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref ShFileInfo info, uint size, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int w, int h, uint step, IntPtr brush, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfoHeader head, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(IntPtr obj);
}
