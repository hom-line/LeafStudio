using System.Text.Json;
using DuplexScanPDF.Imaging.Tiff;
using DuplexScanPDF.Imaging.Enhance;

namespace DuplexScanPDF.Imaging.Tests;

internal static class S51aTiffTests
{
    public static void ComparePillow()
    {
        string fixtureDir = FindFixtureDir();
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(fixtureDir, "MANIFEST.json")));
        foreach (var test in manifest.RootElement.GetProperty("tiff_cases").EnumerateArray())
        {
            string name = test.GetProperty("name").GetString()!;
            PillowTiffImage actual = PillowTiffReader.Read(Path.Combine(fixtureDir, "tiff-" + name + ".tif"));
            Check(actual.Kind == test.GetProperty("kind").GetString(), "kind");
            Check(actual.Width == test.GetProperty("width").GetInt32(), "width");
            Check(actual.Height == test.GetProperty("height").GetInt32(), "height");
            Check(actual.Orientation == test.GetProperty("orientation").GetInt32(), "orientation");
            Check(actual.StoredWidth == test.GetProperty("stored_width").GetInt32(), "stored width");
            Check(actual.StoredHeight == test.GetProperty("stored_height").GetInt32(), "stored height");
            Check(actual.PageWidth == test.GetProperty("page_width").GetDouble(), "page width");
            Check(actual.PageHeight == test.GetProperty("page_height").GetDouble(), "page height");
            Check(actual.Jpeg == test.GetProperty("jpeg").GetBoolean(), "jpeg");
            CompareBytes("pixels", actual.Pixels);
            CompareBytes("rgb", actual.Rgb);
            var enhanceInput = PillowImageReader.Read(Path.Combine(fixtureDir, "tiff-" + name + ".tif"));
            Check(enhanceInput.Width == actual.Width && enhanceInput.Height == actual.Height &&
                enhanceInput.Pixels.AsSpan().SequenceEqual(actual.Rgb), "enhance RGB");

            void Check(bool okay, string field)
            {
                if (!okay) throw new InvalidOperationException($"tiff-{name}: {field} differs");
            }
            void CompareBytes(string suffix, byte[] result)
            {
                byte[] expected = File.ReadAllBytes(Path.Combine(fixtureDir, "tiff-" + name + "." + suffix));
                int first = -1, count = 0, max = 0;
                for (int i = 0; i < Math.Min(expected.Length, result.Length); i++)
                {
                    int delta = Math.Abs(expected[i] - result[i]);
                    if (delta == 0) continue;
                    if (first < 0) first = i;
                    count++;
                    max = Math.Max(max, delta);
                }
                if (first >= 0 || expected.Length != result.Length)
                    throw new InvalidOperationException($"tiff-{name}.{suffix}: first channel {first}, " +
                        $"different channels {count}, maximum difference {max}, " +
                        $"expected length {expected.Length}, actual {result.Length}");
            }
        }
    }

    private static string FindFixtureDir()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "CLAUDE.md")))
                return Path.Combine(dir.FullName, "app", "Imaging.Tests", "fixtures", "s51a");
        throw new DirectoryNotFoundException("Repository root");
    }
}
