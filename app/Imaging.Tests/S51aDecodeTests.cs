using System.Runtime.InteropServices;
using System.Text.Json;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Imaging.Enhance;
using SkiaSharp;

namespace DuplexScanPDF.Imaging.Tests;

internal static class S51aDecodeTests
{
    public static void CompareProductionReader()
    {
        string fixtureDir = Path.Combine(FindRoot(), "app", "Imaging.Tests", "fixtures", "s51a");
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(fixtureDir, "MANIFEST.json")));
        foreach (var test in manifest.RootElement.GetProperty("cases").EnumerateArray())
        {
            string name = test.GetProperty("name").GetString()!;
            foreach (string extension in new[] { "png", "jpg" })
            {
                var image = PillowImageReader.Read(Path.Combine(fixtureDir, name + "." + extension));
                byte[] expected = File.ReadAllBytes(Path.Combine(fixtureDir,
                    name + (extension == "jpg" ? ".decoded.rgb" : ".rgb")));
                Program.True(image.Width == test.GetProperty("width").GetInt32() &&
                    image.Height == test.GetProperty("height").GetInt32() &&
                    image.Pixels.AsSpan().SequenceEqual(expected), name + "." + extension + " Pillow RGB");
            }
        }
        foreach (var test in manifest.RootElement.GetProperty("decode_cases").EnumerateArray())
        {
            string name = test.GetProperty("name").GetString()!;
            string extension = test.GetProperty("extension").GetString()!;
            var image = PillowImageReader.Read(Path.Combine(fixtureDir, "decode-" + name + "." + extension));
            byte[] expected = File.ReadAllBytes(Path.Combine(fixtureDir, "decode-" + name + ".rgb"));
            Program.True(image.Width == test.GetProperty("width").GetInt32() &&
                image.Height == test.GetProperty("height").GetInt32() &&
                image.Pixels.AsSpan().SequenceEqual(expected), "decode-" + name + " Pillow RGB");
        }
    }

    public static void CompareSkiaPixels()
    {
        string root = FindRoot();
        string fixtureDir = Path.Combine(root, "app", "Imaging.Tests", "fixtures", "s51a");
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(fixtureDir, "MANIFEST.json")));
        foreach (var test in manifest.RootElement.GetProperty("cases").EnumerateArray())
        {
            string name = test.GetProperty("name").GetString()!;
            int width = test.GetProperty("width").GetInt32();
            int height = test.GetProperty("height").GetInt32();
            foreach (string extension in new[] { "png", "jpg" })
            {
                byte[] encoded = File.ReadAllBytes(Path.Combine(fixtureDir, name + "." + extension));
                byte[] expected = File.ReadAllBytes(Path.Combine(fixtureDir,
                    name + (extension == "jpg" ? ".decoded.rgb" : ".rgb")));
                using var stream = new MemoryStream(encoded);
                using var codec = SKCodec.Create(stream) ?? throw new InvalidOperationException(name + " codec");
                Program.True(codec.Info.Width == width && codec.Info.Height == height, name + " size");
                var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
                using var bitmap = new SKBitmap(info);
                var status = codec.GetPixels(info, bitmap.GetPixels());
                Program.True(status == SKCodecResult.Success, name + " decode");
                byte[] bgra = new byte[width * height * 4];
                Marshal.Copy(bitmap.GetPixels(), bgra, 0, bgra.Length);
                int first = -1, different = 0, maxDiff = 0;
                for (int pixel = 0; pixel < width * height; pixel++)
                for (int channel = 0; channel < 3; channel++)
                {
                    int at = pixel * 3 + channel;
                    int actual = bgra[pixel * 4 + 2 - channel];
                    int delta = Math.Abs(actual - expected[at]);
                    if (delta == 0) continue;
                    if (first < 0) first = at;
                    different++;
                    maxDiff = Math.Max(maxDiff, delta);
                }
                if (different > 0)
                    throw new InvalidOperationException($"{name}.{extension}: first RGB channel {first}, " +
                        $"different channels {different}, maximum difference {maxDiff}");
            }
        }
        foreach (var test in manifest.RootElement.GetProperty("decode_cases").EnumerateArray())
        {
            string name = test.GetProperty("name").GetString()!;
            string extension = test.GetProperty("extension").GetString()!;
            int width = test.GetProperty("width").GetInt32();
            int height = test.GetProperty("height").GetInt32();
            byte[] encoded = File.ReadAllBytes(Path.Combine(fixtureDir, "decode-" + name + "." + extension));
            byte[] expected = File.ReadAllBytes(Path.Combine(fixtureDir, "decode-" + name + ".rgb"));
            if (name == "gray16")
            {
                var decoded = PillowGray16Png.Decode(encoded);
                Program.True(decoded.Width == width && decoded.Height == height, name + " size");
                Program.True(decoded.Rgb.AsSpan().SequenceEqual(expected), name + " Pillow RGB");
                continue;
            }
            using var stream = new MemoryStream(encoded);
            using var codec = SKCodec.Create(stream) ?? throw new InvalidOperationException(name + " codec");
            int rawWidth = codec.Info.Width, rawHeight = codec.Info.Height;
            var info = new SKImageInfo(rawWidth, rawHeight, SKColorType.Bgra8888, SKAlphaType.Unpremul);
            using var bitmap = new SKBitmap(info);
            var status = codec.GetPixels(info, bitmap.GetPixels());
            Program.True(status == SKCodecResult.Success, name + " decode");
            byte[] bgra = new byte[rawWidth * rawHeight * 4];
            Marshal.Copy(bitmap.GetPixels(), bgra, 0, bgra.Length);
            byte[] rgba = new byte[bgra.Length];
            for (int i = 0; i < bgra.Length; i += 4)
            {
                rgba[i] = bgra[i + 2]; rgba[i + 1] = bgra[i + 1];
                rgba[i + 2] = bgra[i]; rgba[i + 3] = bgra[i + 3];
            }
            var upright = ExifOrientation.Apply(new RgbaImage(rawWidth, rawHeight, rgba),
                extension == "jpg" ? ExifOrientation.Read(encoded) : 1);
            Program.True(upright.Width == width && upright.Height == height, name + " orientation size");
            int first = -1, different = 0, maxDiff = 0;
            for (int pixel = 0; pixel < width * height; pixel++)
            for (int channel = 0; channel < 3; channel++)
            {
                int at = pixel * 3 + channel;
                int delta = Math.Abs(upright.Data[pixel * 4 + channel] - expected[at]);
                if (delta == 0) continue;
                if (first < 0) first = at;
                different++;
                maxDiff = Math.Max(maxDiff, delta);
            }
            if (different > 0)
                throw new InvalidOperationException($"decode-{name}.{extension}: first RGB channel {first}, " +
                    $"different channels {different}, maximum difference {maxDiff}");
        }
    }

    private static string FindRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "CLAUDE.md"))) return dir.FullName;
        throw new DirectoryNotFoundException("Repository root");
    }
}
