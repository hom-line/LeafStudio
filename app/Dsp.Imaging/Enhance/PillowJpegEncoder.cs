using System.Numerics;

namespace DuplexScanPDF.Imaging.Enhance;

/// <summary>
/// Baseline 4:4:4 JPEG for Pillow 13.0.0 quality=92, optimize=True. The algorithms follow
/// the public behavior of Pillow and libjpeg-turbo; this is an independent C# implementation.
/// Input is tightly packed RGB, with no alpha or row padding.
/// </summary>
public static class PillowJpegEncoder
{
    private const int ConstBits = 13;
    private const int Pass1Bits = 2;
    private static readonly int[] Zigzag =
    [
         0,  1,  8, 16,  9,  2,  3, 10,
        17, 24, 32, 25, 18, 11,  4,  5,
        12, 19, 26, 33, 40, 48, 41, 34,
        27, 20, 13,  6,  7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36,
        29, 22, 15, 23, 30, 37, 44, 51,
        58, 59, 52, 45, 38, 31, 39, 46,
        53, 60, 61, 54, 47, 55, 62, 63
    ];
    private static readonly int[] StdLuma =
    [
        16, 11, 10, 16, 24, 40, 51, 61,
        12, 12, 14, 19, 26, 58, 60, 55,
        14, 13, 16, 24, 40, 57, 69, 56,
        14, 17, 22, 29, 51, 87, 80, 62,
        18, 22, 37, 56, 68,109,103, 77,
        24, 35, 55, 64, 81,104,113, 92,
        49, 64, 78, 87,103,121,120,101,
        72, 92, 95, 98,112,100,103, 99
    ];
    private static readonly int[] StdChroma =
    [
        17, 18, 24, 47, 99, 99, 99, 99,
        18, 21, 26, 66, 99, 99, 99, 99,
        24, 26, 56, 99, 99, 99, 99, 99,
        47, 66, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99
    ];

    public static byte[] Encode(ReadOnlySpan<byte> rgb, int width, int height, int dpi)
    {
        if (width <= 0 || width > 65535 || height <= 0 || height > 65535 ||
            (long)width * height * 3 != rgb.Length || dpi < 1 || dpi > 65535)
            throw new ArgumentOutOfRangeException(nameof(width), "Invalid JPEG dimensions, RGB length or DPI.");

        int[] qY = MakeQuant(StdLuma), qC = MakeQuant(StdChroma);
        int blocksWide = (width + 7) / 8, blocksHigh = (height + 7) / 8;
        var blocks = new List<int[]>(checked(blocksWide * blocksHigh * 3));
        var samples = new int[3][] { new int[64], new int[64], new int[64] };
        for (int by = 0; by < blocksHigh; by++)
        for (int bx = 0; bx < blocksWide; bx++)
        {
            for (int iy = 0; iy < 8; iy++)
            for (int ix = 0; ix < 8; ix++)
            {
                int x = Math.Min(width - 1, bx * 8 + ix);
                int y = Math.Min(height - 1, by * 8 + iy);
                int p = (y * width + x) * 3;
                int r = rgb[p], g = rgb[p + 1], b = rgb[p + 2];
                int s = iy * 8 + ix;
                samples[0][s] = ((19595 * r + 38470 * g + 7471 * b + 32768) >> 16) - 128;
                samples[1][s] = ((-11059 * r - 21709 * g + 32768 * b + (128 << 16) + 32767) >> 16) - 128;
                samples[2][s] = ((32768 * r - 27439 * g - 5329 * b + (128 << 16) + 32767) >> 16) - 128;
            }
            for (int component = 0; component < 3; component++)
            {
                int[] work = (int[])samples[component].Clone();
                ForwardDct(work);
                int[] quant = component == 0 ? qY : qC;
                var zz = new int[64];
                for (int i = 0; i < 64; i++)
                {
                    int v = work[Zigzag[i]], divisor = quant[Zigzag[i]] * 8;
                    zz[i] = v < 0 ? -((-v + divisor / 2) / divisor) : (v + divisor / 2) / divisor;
                }
                blocks.Add(zz);
            }
        }

        var freq = new long[4][];
        for (int i = 0; i < 4; i++) freq[i] = new long[257];
        int[] prior = new int[3];
        for (int i = 0; i < blocks.Count; i++)
        {
            int component = i % 3;
            int table = component == 0 ? 0 : 1;
            CountBlock(blocks[i], ref prior[component], freq[table * 2], freq[table * 2 + 1]);
        }
        HuffmanTable[] huff = freq.Select(MakeHuffman).ToArray();

        using var stream = new MemoryStream();
        WriteMarker(stream, 0xD8);
        WriteMarker(stream, 0xE0);
        Write16(stream, 16);
        stream.Write("JFIF\0"u8);
        stream.WriteByte(1); stream.WriteByte(1); stream.WriteByte(1);
        Write16(stream, dpi); Write16(stream, dpi);
        stream.WriteByte(0); stream.WriteByte(0);
        WriteDqt(stream, 0, qY);
        WriteDqt(stream, 1, qC);
        WriteMarker(stream, 0xC0);
        Write16(stream, 17);
        stream.WriteByte(8);
        Write16(stream, height); Write16(stream, width);
        stream.WriteByte(3);
        for (int i = 0; i < 3; i++)
        {
            stream.WriteByte((byte)(i + 1));
            stream.WriteByte(0x11);
            stream.WriteByte((byte)(i == 0 ? 0 : 1));
        }
        WriteDht(stream, 0x00, huff[0]);
        WriteDht(stream, 0x10, huff[1]);
        WriteDht(stream, 0x01, huff[2]);
        WriteDht(stream, 0x11, huff[3]);
        WriteMarker(stream, 0xDA);
        Write16(stream, 12);
        stream.WriteByte(3);
        stream.WriteByte(1); stream.WriteByte(0x00);
        stream.WriteByte(2); stream.WriteByte(0x11);
        stream.WriteByte(3); stream.WriteByte(0x11);
        stream.WriteByte(0); stream.WriteByte(63); stream.WriteByte(0);

        var bits = new BitWriter(stream);
        Array.Clear(prior);
        for (int i = 0; i < blocks.Count; i++)
        {
            int component = i % 3;
            int table = component == 0 ? 0 : 2;
            WriteBlock(bits, blocks[i], ref prior[component], huff[table], huff[table + 1]);
        }
        bits.Finish();
        WriteMarker(stream, 0xD9);
        return stream.ToArray();
    }

    private static int[] MakeQuant(int[] standard)
    {
        // quality 92: the JPEG quality scaling rule gives 200 - 2 * 92 = 16.
        return standard.Select(v => Math.Clamp((v * 16 + 50) / 100, 1, 255)).ToArray();
    }

    private static int Descale(long value, int shift) => (int)((value + (1L << (shift - 1))) >> shift);

    private static void ForwardDct(int[] d)
    {
        for (int row = 0; row < 8; row++)
        {
            int o = row * 8;
            int tmp0 = d[o] + d[o + 7], tmp7 = d[o] - d[o + 7];
            int tmp1 = d[o + 1] + d[o + 6], tmp6 = d[o + 1] - d[o + 6];
            int tmp2 = d[o + 2] + d[o + 5], tmp5 = d[o + 2] - d[o + 5];
            int tmp3 = d[o + 3] + d[o + 4], tmp4 = d[o + 3] - d[o + 4];
            int tmp10 = tmp0 + tmp3, tmp13 = tmp0 - tmp3;
            int tmp11 = tmp1 + tmp2, tmp12 = tmp1 - tmp2;
            d[o] = (tmp10 + tmp11) << Pass1Bits;
            d[o + 4] = (tmp10 - tmp11) << Pass1Bits;
            long z1 = (long)(tmp12 + tmp13) * 4433;
            d[o + 2] = Descale(z1 + (long)tmp13 * 6270, ConstBits - Pass1Bits);
            d[o + 6] = Descale(z1 - (long)tmp12 * 15137, ConstBits - Pass1Bits);
            OddPass(d, o, 1, tmp4, tmp5, tmp6, tmp7, ConstBits - Pass1Bits);
        }
        for (int col = 0; col < 8; col++)
        {
            int tmp0 = d[col] + d[56 + col], tmp7 = d[col] - d[56 + col];
            int tmp1 = d[8 + col] + d[48 + col], tmp6 = d[8 + col] - d[48 + col];
            int tmp2 = d[16 + col] + d[40 + col], tmp5 = d[16 + col] - d[40 + col];
            int tmp3 = d[24 + col] + d[32 + col], tmp4 = d[24 + col] - d[32 + col];
            int tmp10 = tmp0 + tmp3, tmp13 = tmp0 - tmp3;
            int tmp11 = tmp1 + tmp2, tmp12 = tmp1 - tmp2;
            d[col] = Descale(tmp10 + tmp11, Pass1Bits);
            d[32 + col] = Descale(tmp10 - tmp11, Pass1Bits);
            long z1 = (long)(tmp12 + tmp13) * 4433;
            d[16 + col] = Descale(z1 + (long)tmp13 * 6270, ConstBits + Pass1Bits);
            d[48 + col] = Descale(z1 - (long)tmp12 * 15137, ConstBits + Pass1Bits);
            OddPass(d, col, 8, tmp4, tmp5, tmp6, tmp7, ConstBits + Pass1Bits);
        }
    }

    private static void OddPass(int[] d, int o, int stride, int t4, int t5, int t6, int t7, int shift)
    {
        int z1 = t4 + t7, z2 = t5 + t6, z3 = t4 + t6, z4 = t5 + t7;
        long z5 = (long)(z3 + z4) * 9633;
        long a = (long)t4 * 2446, b = (long)t5 * 16819;
        long c = (long)t6 * 25172, e = (long)t7 * 12299;
        long f = (long)z1 * -7373, g = (long)z2 * -20995;
        long h = (long)z3 * -16069 + z5, j = (long)z4 * -3196 + z5;
        d[o + 7 * stride] = Descale(a + f + h, shift);
        d[o + 5 * stride] = Descale(b + g + j, shift);
        d[o + 3 * stride] = Descale(c + g + h, shift);
        d[o + stride] = Descale(e + f + j, shift);
    }

    private static int Category(int value) => value == 0 ? 0 : 32 - BitOperations.LeadingZeroCount((uint)Math.Abs(value));

    private static void CountBlock(int[] b, ref int previous, long[] dc, long[] ac)
    {
        int diff = b[0] - previous;
        previous = b[0];
        dc[Category(diff)]++;
        int run = 0;
        for (int i = 1; i < 64; i++)
        {
            if (b[i] == 0) { run++; continue; }
            while (run > 15) { ac[0xF0]++; run -= 16; }
            ac[(run << 4) | Category(b[i])]++;
            run = 0;
        }
        if (run != 0) ac[0]++;
    }

    private sealed class HuffmanTable
    {
        public required byte[] LengthCounts { get; init; }
        public required byte[] Symbols { get; init; }
        public required int[] Codes { get; init; }
        public required int[] Sizes { get; init; }
    }

    private static HuffmanTable MakeHuffman(long[] input)
    {
        const int maxClen = 32;
        var freq = (long[])input.Clone();
        var codeSize = new int[257];
        var others = new int[257];
        Array.Fill(others, -1);
        freq[256] = 1; // Pseudo-symbol prevents an all-ones Huffman code.
        while (true)
        {
            int c1 = -1, c2 = -1;
            long v1 = long.MaxValue, v2 = long.MaxValue;
            for (int i = 0; i <= 256; i++)
                if (freq[i] != 0 && freq[i] <= v1) { v1 = freq[i]; c1 = i; }
            for (int i = 0; i <= 256; i++)
                if (i != c1 && freq[i] != 0 && freq[i] <= v2) { v2 = freq[i]; c2 = i; }
            if (c2 < 0) break;
            freq[c1] += freq[c2]; freq[c2] = 0;
            codeSize[c1]++;
            while (others[c1] >= 0) { c1 = others[c1]; codeSize[c1]++; }
            others[c1] = c2;
            codeSize[c2]++;
            while (others[c2] >= 0) { c2 = others[c2]; codeSize[c2]++; }
        }
        var counts = new int[maxClen + 1];
        for (int i = 0; i <= 256; i++)
            if (codeSize[i] > 0) counts[codeSize[i]]++;
        for (int i = maxClen; i > 16; i--)
        {
            while (counts[i] > 0)
            {
                int j = i - 2;
                while (counts[j] == 0) j--;
                counts[i] -= 2;
                counts[i - 1]++;
                counts[j + 1] += 2;
                counts[j]--;
            }
        }
        int last = 16;
        while (counts[last] == 0) last--;
        counts[last]--; // Remove the pseudo-symbol.

        var symbols = new List<byte>();
        for (int size = 1; size <= maxClen; size++)
        for (int value = 0; value < 256; value++)
            if (codeSize[value] == size) symbols.Add((byte)value);
        int keep = counts.Skip(1).Take(16).Sum();
        if (symbols.Count < keep) throw new InvalidOperationException("Invalid Huffman frequencies.");
        if (symbols.Count > keep) symbols.RemoveRange(keep, symbols.Count - keep);
        var lengthCounts = new byte[16];
        var codes = new int[256];
        var sizes = new int[256];
        int code = 0, p = 0;
        for (int len = 1; len <= 16; len++)
        {
            lengthCounts[len - 1] = checked((byte)counts[len]);
            for (int n = 0; n < counts[len]; n++)
            {
                int symbol = symbols[p++];
                codes[symbol] = code++;
                sizes[symbol] = len;
            }
            code <<= 1;
        }
        return new HuffmanTable { LengthCounts = lengthCounts, Symbols = symbols.ToArray(), Codes = codes, Sizes = sizes };
    }

    private static void WriteBlock(BitWriter writer, int[] b, ref int previous, HuffmanTable dc, HuffmanTable ac)
    {
        int diff = b[0] - previous;
        previous = b[0];
        int category = Category(diff);
        writer.Put(dc.Codes[category], dc.Sizes[category]);
        if (category > 0) writer.Put(diff < 0 ? diff - 1 : diff, category);
        int run = 0;
        for (int i = 1; i < 64; i++)
        {
            int value = b[i];
            if (value == 0) { run++; continue; }
            while (run > 15)
            {
                writer.Put(ac.Codes[0xF0], ac.Sizes[0xF0]);
                run -= 16;
            }
            category = Category(value);
            int symbol = run * 16 + category;
            writer.Put(ac.Codes[symbol], ac.Sizes[symbol]);
            writer.Put(value < 0 ? value - 1 : value, category);
            run = 0;
        }
        if (run != 0) writer.Put(ac.Codes[0], ac.Sizes[0]);
    }

    private sealed class BitWriter(Stream stream)
    {
        private ulong _bits;
        private int _count;

        public void Put(int value, int length)
        {
            if (length == 0) throw new InvalidOperationException("Missing Huffman code.");
            _bits = (_bits << length) | ((uint)value & ((1u << length) - 1));
            _count += length;
            while (_count >= 8)
            {
                _count -= 8;
                int b = (int)((_bits >> _count) & 255);
                stream.WriteByte((byte)b);
                if (b == 255) stream.WriteByte(0);
            }
        }

        public void Finish()
        {
            if (_count > 0) Put((1 << (8 - _count)) - 1, 8 - _count);
        }
    }

    private static void WriteMarker(Stream stream, byte marker)
    {
        stream.WriteByte(255);
        stream.WriteByte(marker);
    }

    private static void Write16(Stream stream, int value)
    {
        stream.WriteByte((byte)(value >> 8));
        stream.WriteByte((byte)value);
    }

    private static void WriteDqt(Stream stream, int id, int[] q)
    {
        WriteMarker(stream, 0xDB); Write16(stream, 67); stream.WriteByte((byte)id);
        for (int i = 0; i < 64; i++) stream.WriteByte((byte)q[Zigzag[i]]);
    }

    private static void WriteDht(Stream stream, int id, HuffmanTable table)
    {
        WriteMarker(stream, 0xC4);
        Write16(stream, 19 + table.Symbols.Length);
        stream.WriteByte((byte)id);
        stream.Write(table.LengthCounts);
        stream.Write(table.Symbols);
    }
}
