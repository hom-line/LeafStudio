using System.Buffers.Binary;
using System.Text.Json;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Imaging.Enhance;

namespace DuplexScanPDF.Imaging.Tests;

internal static class S51aPageTests
{
    public static void ComparePillow()
    {
        string fixtureDir = Path.Combine(FindRoot(), "app", "Imaging.Tests", "fixtures", "s51a");
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(fixtureDir, "MANIFEST.json")));
        foreach (var test in manifest.RootElement.GetProperty("page_cases").EnumerateArray())
        {
            string name = test.GetProperty("name").GetString()!;
            string extension = test.GetProperty("extension").GetString()!;
            string prefix = Path.Combine(fixtureDir, "page-" + name);
            var actual = PillowPageReader.Load(prefix + "." + extension);
            Check(actual.Kind == test.GetProperty("kind").GetString(), "kind");
            Check(actual.Width == test.GetProperty("width").GetInt32(), "width");
            Check(actual.Height == test.GetProperty("height").GetInt32(), "height");
            Check(actual.Orientation == test.GetProperty("orientation").GetInt32(), "orientation");
            Check(actual.StoredWidth == test.GetProperty("stored_width").GetInt32(), "stored width");
            Check(actual.StoredHeight == test.GetProperty("stored_height").GetInt32(), "stored height");
            Check(actual.PageWidth == test.GetProperty("page_width").GetDouble(), "page width");
            Check(actual.PageHeight == test.GetProperty("page_height").GetDouble(), "page height");
            Check(actual.Jpeg == test.GetProperty("jpeg").GetBoolean(), "jpeg");
            byte[] expected = File.ReadAllBytes(prefix + ".pixels");
            int first = -1, different = 0, max = 0;
            for (int i = 0; i < Math.Min(expected.Length, actual.Pixels.Length); i++)
            {
                int delta = Math.Abs(expected[i] - actual.Pixels[i]);
                if (delta == 0) continue;
                if (first < 0) first = i;
                different++;
                max = Math.Max(max, delta);
            }
            if (first >= 0 || expected.Length != actual.Pixels.Length)
                throw new InvalidOperationException($"page-{name}: first byte {first}, different bytes {different}, " +
                    $"max difference {max}, lengths {expected.Length}/{actual.Pixels.Length}, " +
                    $"first values {expected[Math.Max(first, 0)]}/{actual.Pixels[Math.Max(first, 0)]}");
            var rgb = PillowImageReader.Read(prefix + "." + extension);
            byte[] expectedRgb = File.ReadAllBytes(prefix + ".rgb");
            Check(rgb.Width == actual.Width && rgb.Height == actual.Height &&
                rgb.Pixels.AsSpan().SequenceEqual(expectedRgb), "enhance RGB");

            void Check(bool okay, string field)
            {
                if (!okay) throw new InvalidOperationException($"page-{name}: {field} differs; actual " +
                    $"{actual.Kind} {actual.Width}x{actual.Height} orientation={actual.Orientation} " +
                    $"stored={actual.StoredWidth}x{actual.StoredHeight} page={actual.PageWidth}x{actual.PageHeight} jpeg={actual.Jpeg}");
            }
        }
    }

    public static void PixelLimit()
    {
        string fixtureDir = Path.Combine(FindRoot(), "app", "Imaging.Tests", "fixtures", "s51a");
        byte[] bmp = File.ReadAllBytes(Path.Combine(fixtureDir, "page-bmp-dpi.bmp"));
        string dir = Path.Combine(FindRoot(), "tmp", "s51a", "pixel-limit");
        Directory.CreateDirectory(dir);
        string huge = Path.Combine(dir, "over-limit.bmp");
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(18, 4), 10_001);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(22, 4), 10_000);
        File.WriteAllBytes(huge, bmp);
        using var host = new AlgoHost(null, Path.Combine(dir, "service"));
        var ops = new AlgoOps(host);
        Eq("IMAGE_PIXEL_LIMIT", () => ops.ImageLoad(huge));
        Eq("IMAGE_PIXEL_LIMIT", () => ops.Enhance(huge, 72, 72, "light"));
        byte[] png = File.ReadAllBytes(Path.Combine(fixtureDir, "page-png-plain.png"));
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16, 4), 10_001);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20, 4), 10_000);
        string hugePng = Path.Combine(dir, "over-limit.png");
        File.WriteAllBytes(hugePng, png);
        Eq("IMAGE_PIXEL_LIMIT", () => ops.ImageLoad(hugePng));
        Eq("IMAGE_PIXEL_LIMIT", () => ops.Enhance(hugePng, 72, 72, "light"));
        byte[] tiff = File.ReadAllBytes(Path.Combine(fixtureDir, "tiff-rgb-none.tif"));
        int ifd = BinaryPrimitives.ReadInt32LittleEndian(tiff.AsSpan(4, 4));
        int entries = BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(ifd, 2));
        for (int i = 0; i < entries; i++)
        {
            int at = ifd + 2 + i * 12;
            int tag = BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(at, 2));
            if (tag is 256 or 257 or 278)
            {
                int value = tag == 256 ? 10_001 : 10_000;
                if (BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(at + 2, 2)) == 3)
                    BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(at + 8, 2), checked((ushort)value));
                else BinaryPrimitives.WriteInt32LittleEndian(tiff.AsSpan(at + 8, 4), value);
            }
        }
        string hugeTiff = Path.Combine(dir, "over-limit.tif");
        File.WriteAllBytes(hugeTiff, tiff);
        Eq("IMAGE_PIXEL_LIMIT", () => ops.ImageLoad(hugeTiff));
        Eq("IMAGE_PIXEL_LIMIT", () => ops.Enhance(hugeTiff, 72, 72, "light"));
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(18, 4), 20_000);
        File.WriteAllBytes(huge, bmp);
        Eq("IMAGE_DATA_INVALID", () => ops.ImageLoad(huge));
        Eq("SOURCE_NOT_FOUND", () => ops.ImageLoad(Path.Combine(dir, "missing.bmp")));
        Eq("SOURCE_NOT_FOUND", () => ops.Enhance(Path.Combine(dir, "missing.bmp"), 72, 72, "light"));
    }

    private static void Eq(string expected, Action action)
    {
        string actual;
        try { action(); actual = "OK"; }
        catch (AlgoException ex) { actual = ex.Code; }
        if (actual != expected) throw new InvalidOperationException($"expected {expected}, got {actual}");
    }

    private static string FindRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "CLAUDE.md"))) return dir.FullName;
        throw new DirectoryNotFoundException("Repository root");
    }
}
