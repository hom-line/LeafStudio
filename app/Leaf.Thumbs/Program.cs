using System.Runtime.InteropServices;
using System.Text;

namespace DuplexScanPDF.Thumbs;

/// <summary>VW0b (W10 A): the 縮圖幫手. One request a line on standard input: <c>side TAB path TAB out</c>; one answer a line on
/// standard output: <c>ok</c> (the picture is in <c>out</c>) or <c>err CODE</c>. The picture file: "LTH1", width and height
/// (int32, little endian), then premultiplied BGRA rows, top down. It asks Windows for a thumbnail only (never an icon and never
/// the file's content itself), writes nothing but <c>out</c> (a new file) and ends when standard input closes.</summary>
internal static class Program
{
    public const int MaxSide = 1024;

    [STAThread]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static int Main()
    {
        var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        while (input.ReadLine() is { } line)
        {
            string answer;
            try { answer = Answer(line); }
            catch (Exception) { answer = "err THUMB_FAILED"; }
            output.WriteLine(answer);
        }
        return 0;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static string Answer(string line)
    {
        var parts = line.Split('\t');
        if (parts.Length != 3 || !int.TryParse(parts[0], out int side) || side < 16 || side > MaxSide
            || !Path.IsPathFullyQualified(parts[1]) || !Path.IsPathFullyQualified(parts[2]))
            return "err THUMB_BAD_REQUEST";
        if (!File.Exists(parts[1])) return "err THUMB_NO_FILE";
        var pixels = Shell.Thumbnail(parts[1], side);
        if (pixels is null) return "err THUMB_NONE";
        using (var f = new FileStream(parts[2], FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            f.Write("LTH1"u8);
            Span<byte> size = stackalloc byte[8];
            BitConverter.TryWriteBytes(size[..4], pixels.Value.Width);
            BitConverter.TryWriteBytes(size[4..], pixels.Value.Height);
            f.Write(size);
            f.Write(pixels.Value.Bgra);
        }
        return "ok";
    }
}

/// <summary>Windows' thumbnail of a file (IShellItemImageFactory, thumbnail only), at most side x side.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal static class Shell
{
    private const int ThumbnailOnly = 0x8;

    public static (byte[] Bgra, int Width, int Height)? Thumbnail(string path, int side)
    {
        var iid = typeof(IShellItemImageFactory).GUID;
        if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var factory) != 0 || factory is null) return null;
        IntPtr bitmap = IntPtr.Zero;
        try
        {
            if (factory.GetImage(new Size { Cx = side, Cy = side }, ThumbnailOnly, out bitmap) != 0 || bitmap == IntPtr.Zero) return null;
            return Pixels(bitmap);
        }
        finally
        {
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            Marshal.ReleaseComObject(factory);
        }
    }

    private static (byte[], int, int)? Pixels(IntPtr bitmap)
    {
        var bm = new BitmapFacts();
        if (GetObject(bitmap, Marshal.SizeOf<BitmapFacts>(), ref bm) == 0 || bm.Width <= 0 || bm.Height == 0) return null;
        int w = bm.Width, h = Math.Abs(bm.Height);
        if (w > Program.MaxSide * 2 || h > Program.MaxSide * 2) return null;
        var info = new BitmapInfoHeader { Size = Marshal.SizeOf<BitmapInfoHeader>(), Width = w, Height = -h, Planes = 1, BitCount = 32 };
        var bgra = new byte[w * h * 4];
        IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
        try
        {
            if (GetDIBits(dc, bitmap, 0, (uint)h, bgra, ref info, 0) != h) return null;
        }
        finally { DeleteDC(dc); }
        bool anyAlpha = false;
        for (int i = 3; i < bgra.Length; i += 4) if (bgra[i] != 0) { anyAlpha = true; break; }
        if (!anyAlpha) for (int i = 3; i < bgra.Length; i += 4) bgra[i] = 255;          // a picture without alpha: opaque
        return (bgra, w, h);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Size { public int Cx, Cy; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapFacts { public int Type, Width, Height, WidthBytes; public ushort Planes, BitsPixel; public IntPtr Bits; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(Size size, int flags, out IntPtr bitmap);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? item);

    [DllImport("gdi32.dll")]
    private static extern int GetObject(IntPtr handle, int size, ref BitmapFacts facts);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, [Out] byte[] bits, ref BitmapInfoHeader info, uint usage);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);
}
