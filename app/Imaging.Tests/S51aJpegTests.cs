using System.Text.Json;
using DuplexScanPDF.Imaging.Enhance;

namespace DuplexScanPDF.Imaging.Tests;

internal static class S51aJpegTests
{
    public static void ComparePillow()
    {
        string root = FindRoot();
        string fixtureDir = Path.Combine(root, "app", "Imaging.Tests", "fixtures", "s51a");
        string candidateDir = Path.Combine(root, "tmp", "s51a", "candidates");
        Directory.CreateDirectory(candidateDir);
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(fixtureDir, "MANIFEST.json")));
        foreach (var test in manifest.RootElement.GetProperty("cases").EnumerateArray())
        {
            string name = test.GetProperty("name").GetString()!;
            int width = test.GetProperty("width").GetInt32();
            int height = test.GetProperty("height").GetInt32();
            int dpi = test.GetProperty("dpi").GetInt32();
            byte[] rgb = File.ReadAllBytes(Path.Combine(fixtureDir, name + ".rgb"));
            byte[] expected = File.ReadAllBytes(Path.Combine(fixtureDir, name + ".jpg"));
            byte[] actual = PillowJpegEncoder.Encode(rgb, width, height, dpi);
            if (actual.AsSpan().SequenceEqual(expected)) continue;
            string path = Path.Combine(candidateDir, name + ".jpg");
            File.WriteAllBytes(path, actual);
            int first = 0;
            while (first < Math.Min(expected.Length, actual.Length) && expected[first] == actual[first]) first++;
            string value = first < Math.Min(expected.Length, actual.Length)
                ? $"expected {expected[first]:X2}, actual {actual[first]:X2}"
                : "one output ended";
            throw new InvalidOperationException($"{name}: first difference at {first} ({value}); " +
                $"length expected {expected.Length}, actual {actual.Length}; candidate {path}");
        }
    }

    public static void CompareRgbStages()
    {
        string root = FindRoot();
        string fixtureDir = Path.Combine(root, "app", "Imaging.Tests", "fixtures", "s51a");
        string candidateDir = Path.Combine(root, "tmp", "s51a", "candidates");
        Directory.CreateDirectory(candidateDir);
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(fixtureDir, "MANIFEST.json")));
        foreach (var test in manifest.RootElement.GetProperty("pipeline_cases").EnumerateArray())
        {
            string name = test.GetProperty("name").GetString()!;
            int width = test.GetProperty("width").GetInt32();
            int height = test.GetProperty("height").GetInt32();
            int targetWidth = test.GetProperty("target_width").GetInt32();
            int targetHeight = test.GetProperty("target_height").GetInt32();
            string level = test.GetProperty("level").GetString()!;
            byte[] input = File.ReadAllBytes(Path.Combine(fixtureDir, name + ".input.rgb"));
            byte[] resized = PillowEnhanceRgb.Resize(input, width, height, targetWidth, targetHeight);
            Compare("resize", resized);
            float contrastFactor = level switch { "light" => 1.12f, "standard" => 1.28f, _ => 1.38f };
            byte[] contrast = PillowEnhanceRgb.Contrast(resized, targetWidth, targetHeight, contrastFactor);
            Compare("contrast", contrast);
            float sharpFactor = level switch { "light" => 1.08f, "standard" => 1.18f, _ => 1.26f };
            byte[] sharp = PillowEnhanceRgb.Sharpness(contrast, targetWidth, targetHeight, sharpFactor);
            Compare("sharp", sharp);
            if (level == "high")
            {
                Compare("gaussian", PillowEnhanceRgb.GaussianBlur(sharp, targetWidth, targetHeight, 1.05));
                Compare("unsharp", PillowEnhanceRgb.UnsharpMask(sharp, targetWidth, targetHeight));
            }

            void Compare(string stage, byte[] actual)
            {
                byte[] expected = File.ReadAllBytes(Path.Combine(fixtureDir, name + "." + stage + ".rgb"));
                if (actual.AsSpan().SequenceEqual(expected)) return;
                string path = Path.Combine(candidateDir, name + "." + stage + ".rgb");
                File.WriteAllBytes(path, actual);
                int first = 0, different = 0, maxDiff = 0;
                for (int i = 0; i < Math.Min(expected.Length, actual.Length); i++)
                {
                    if (expected[i] != actual[i])
                    {
                        if (different == 0) first = i;
                        different++;
                        maxDiff = Math.Max(maxDiff, Math.Abs(expected[i] - actual[i]));
                    }
                }
                throw new InvalidOperationException($"{name}.{stage}: first channel {first}, " +
                    $"different channels {different}, maximum difference {maxDiff}; candidate {path}");
            }
        }
    }

    private static string FindRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "CLAUDE.md"))) return dir.FullName;
        throw new DirectoryNotFoundException("Repository root");
    }
}
