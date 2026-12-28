namespace DuplexScanPDF.Notes.Ink;

/// <summary>S4.6b2: a picture's pixel size read from its header (PNG IHDR, JPEG SOFn), without decoding it. WPF's
/// BitmapImage reports the same stored size (it does not turn the picture by its EXIF orientation), so the decoded
/// height test_notes measures can be worked out before the picture is decoded at all.</summary>
public static class PictureHeader
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>The width and height, or false when the bytes are not a PNG or JPEG with a readable size.</summary>
    public static bool TrySize(ReadOnlySpan<byte> data, out int width, out int height)
    {
        width = height = 0;
        if (data.Length >= 24 && data[..8].SequenceEqual(PngSignature) && data[12] == (byte)'I' && data[13] == (byte)'H'
            && data[14] == (byte)'D' && data[15] == (byte)'R')
        {
            long w = Big32(data, 16), h = Big32(data, 20);
            if (w is < 1 or > int.MaxValue || h is < 1 or > int.MaxValue) return false;
            width = (int)w; height = (int)h;
            return true;
        }
        if (data.Length >= 4 && data[0] == 0xFF && data[1] == 0xD8) return Jpeg(data, out width, out height);
        return false;
    }

    private static bool Jpeg(ReadOnlySpan<byte> data, out int width, out int height)
    {
        width = height = 0;
        int i = 2;
        while (i + 1 < data.Length)
        {
            if (data[i] != 0xFF) return false;
            byte marker = data[i + 1];
            if (marker == 0xFF) { i++; continue; }                                   // fill byte
            i += 2;
            if (marker is 0x01 or (>= 0xD0 and <= 0xD7)) continue;                   // no length
            if (marker is 0xD9 or 0xDA) return false;                               // end, or the scan before any frame
            if (i + 2 > data.Length) return false;
            int length = data[i] << 8 | data[i + 1];
            if (length < 2 || i + length > data.Length) return false;
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                if (length < 7) return false;
                height = data[i + 3] << 8 | data[i + 4];
                width = data[i + 5] << 8 | data[i + 6];
                return width > 0 && height > 0;
            }
            i += length;
        }
        return false;
    }

    private static long Big32(ReadOnlySpan<byte> d, int at) => (long)d[at] << 24 | (long)d[at + 1] << 16 | (long)d[at + 2] << 8 | d[at + 3];
}
