using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Imaging.Tests;

internal static class S51aNoPythonTests
{
    public static void EnhanceAndImageLoad()
    {
        string root = FindRoot();
        string dir = Path.Combine(root, "tmp", "s51a", "fake-worker-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string log = Path.Combine(dir, "commands.txt");
        string process = Environment.ProcessPath ?? throw new InvalidOperationException("Test executable path");
        using var host = new AlgoHost([process, "--s51a-fake-worker", log], Path.Combine(dir, "service"));
        var algo = new AlgoOps(host);
        string fixtures = Path.Combine(root, "app", "Imaging.Tests", "fixtures", "s51a");
        byte[] jpeg = algo.Enhance(Path.Combine(fixtures, "gradient-8x8.png"), 72, 72, "light");
        Program.True(jpeg.Length > 4 && jpeg[0] == 0xff && jpeg[1] == 0xd8, "C# enhancement JPEG");
        LoadedImage tiff = algo.ImageLoad(Path.Combine(fixtures, "tiff-rgb-none.tif"));
        Program.True(tiff.Kind == "bgr" && tiff.Width == 17 && tiff.Height == 11, "C# TIFF load");
        Program.True(host.SentCommands.Count == 0 && !File.Exists(log), "no Python commands sent");
    }

    private static string FindRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "CLAUDE.md"))) return dir.FullName;
        throw new DirectoryNotFoundException("Repository root");
    }
}
