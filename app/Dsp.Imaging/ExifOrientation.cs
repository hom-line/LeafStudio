namespace DuplexScanPDF.Imaging;

/// <summary>JPEG EXIF orientation (tag 0x0112) read from the APP1 segment without any library, and applied to pixels.</summary>
public static class ExifOrientation
{
    /// <summary>Orientation 1-8 of a JPEG file, 1 when absent, unreadable or not a JPEG. Reads only the bytes it needs
    /// and never throws on malformed data.</summary>
    public static int Read(ReadOnlySpan<byte> file)
    {
        try { return ReadCore(file); }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentOutOfRangeException) { return 1; }
    }

    private static int ReadCore(ReadOnlySpan<byte> f)
    {
        if (f.Length < 4 || f[0] != 0xFF || f[1] != 0xD8) return 1;
        int p = 2;
        while (p + 4 <= f.Length)
        {
            if (f[p] != 0xFF) return 1;
            byte marker = f[p + 1];
            if (marker == 0xD9 || marker == 0xDA) return 1;
            int len = (f[p + 2] << 8) | f[p + 3];
            if (len < 2 || p + 2 + len > f.Length) return 1;
            if (marker == 0xE1 && len >= 8 && f.Slice(p + 4, 6).SequenceEqual("Exif\0\0"u8))
                return FromTiff(f.Slice(p + 10, len - 8).ToArray());
            p += 2 + len;
        }
        return 1;
    }

    private static int FromTiff(byte[] t)
    {
        if (t.Length < 8) return 1;
        bool le = t[0] == (byte)'I' && t[1] == (byte)'I';
        if (!le && !(t[0] == (byte)'M' && t[1] == (byte)'M')) return 1;
        int U16(int o) => le ? t[o] | (t[o + 1] << 8) : (t[o] << 8) | t[o + 1];
        long U32(int o) => le ? (uint)(t[o] | (t[o + 1] << 8) | (t[o + 2] << 16) | (t[o + 3] << 24))
                              : (uint)((t[o] << 24) | (t[o + 1] << 16) | (t[o + 2] << 8) | t[o + 3]);
        if (U16(2) != 42) return 1;
        long ifd = U32(4);
        if (ifd < 8 || ifd + 2 > t.Length) return 1;
        int n = U16((int)ifd);
        for (int i = 0; i < n; i++)
        {
            int e = (int)ifd + 2 + 12 * i;
            if (e + 12 > t.Length) return 1;
            if (U16(e) == 0x0112)
            {
                int v = U16(e + 8);
                return v is >= 1 and <= 8 ? v : 1;
            }
        }
        return 1;
    }

    /// <summary>The upright image for a picture stored with <paramref name="orientation"/> (EXIF meaning: 2 mirror,
    /// 3 rotate 180, 4 flip, 5 transpose, 6 rotate 90 clockwise, 7 transverse, 8 rotate 90 counter-clockwise).</summary>
    public static RgbaImage Apply(RgbaImage img, int orientation)
    {
        if (orientation is < 2 or > 8) return img;
        int w = img.Width, h = img.Height;
        bool swap = orientation >= 5;
        int ow = swap ? h : w, oh = swap ? w : h;
        var outImg = new RgbaImage(ow, oh);
        var s = img.Data;
        var d = outImg.Data;
        for (int y = 0; y < oh; y++)
        for (int x = 0; x < ow; x++)
        {
            // Source pixel shown at output (x, y).
            (int sx, int sy) = orientation switch
            {
                2 => (w - 1 - x, y),
                3 => (w - 1 - x, h - 1 - y),
                4 => (x, h - 1 - y),
                5 => (y, x),
                6 => (y, h - 1 - x),
                7 => (w - 1 - y, h - 1 - x),
                _ => (w - 1 - y, x),
            };
            Buffer.BlockCopy(s, (sy * w + sx) * 4, d, (y * ow + x) * 4, 4);
        }
        return outImg;
    }
}
