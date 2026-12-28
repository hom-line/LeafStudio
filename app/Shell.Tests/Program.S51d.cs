using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Imaging.Enhance;
using DuplexScanPDF.Shell.UI.Restore;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    private static void T206BgPreprocessParity()
    {
        string folder = S53aRef("t206");
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")))!.AsArray();
        foreach (var item in manifest)
        {
            string name = (string)item!["name"]!;
            int width = (int)item["width"]!, height = (int)item["height"]!;
            var got = BgPreprocess.Prepare(S53aBytes(Path.Combine(folder, name + ".rgba")), width, height);
            S53aSameHash(folder, name + ".rgb1024", got.ResizedRgb, name + " resized RGB");
            S53aSameHash(folder, name + ".tensor", FloatBits(got.Tensor), name + " tensor float32 bits");
        }
    }

    private static void T207BgFullParity()
    {
        string folder = NewDir("s51d-full-parity");
        string reference = S53aRef("t207");
        string model = Path.Combine(_repo, "models", "bg", "BiRefNet-general-bb_swin_v1_tiny-epoch_232.onnx");
        string worker = Path.Combine(AppContext.BaseDirectory, "DuplexScanPDF.BgWorker.exe");
        var cases = new List<(string Name, RgbaImage Image)>();
        foreach (bool gradient in new[] { false, true })
        {
            const int width = 640, height = 480, cx = 320, cy = 240, radius = 148;
            var image = new RgbaImage(width, height);
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                double nx = (x + 0.5 - cx) / radius, ny = (y + 0.5 - cy) / radius;
                double r2 = nx * nx + ny * ny;
                int i = (y * width + x) * 4;
                if (r2 <= 1)
                {
                    double light = 0.4 + 0.6 * Math.Max(0, 0.87 * Math.Sqrt(1 - r2) - 0.32 * nx - 0.37 * ny);
                    image.Data[i] = (byte)(245 * light);
                    image.Data[i + 1] = (byte)(131 * light);
                    image.Data[i + 2] = (byte)(29 * light);
                }
                else
                {
                    int bg = gradient ? 84 + 96 * x / width + 30 * y / height : 158;
                    image.Data[i] = (byte)bg;
                    image.Data[i + 1] = (byte)(bg + 15);
                    image.Data[i + 2] = (byte)(bg + 34);
                }
                image.Data[i + 3] = 255;
            }
            cases.Add((gradient ? "i25-gradient" : "i25-solid", image));
        }
        cases.Add(("i28-photo", ImageIo.Decode(Path.Combine(_repo, "app", "Imaging.Tests", "RealPhotos", "sequences", "page-turn-065.jpg"))));
        foreach (var (name, width, height, fill) in new[]
        {
            ("tiny", 7, 5, (byte)0), ("wide", 8000, 40, (byte)0),
            ("tall-limit", 40, 8000, (byte)0), ("white", 137, 113, (byte)255),
            ("black", 137, 113, (byte)1), ("transparent", 13, 17, (byte)2),
        })
        {
            var image = new RgbaImage(width, height);
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = (y * width + x) * 4;
                image.Data[i] = fill == 0 || fill == 2 ? (byte)((x * 17 + y * 31) % 256) : fill == 1 ? (byte)0 : (byte)255;
                image.Data[i + 1] = fill == 0 || fill == 2 ? (byte)((x * 7 + y * 53 + 41) % 256) : fill == 1 ? (byte)0 : (byte)255;
                image.Data[i + 2] = fill == 0 || fill == 2 ? (byte)((x * 29 + y * 3 + 87) % 256) : fill == 1 ? (byte)0 : (byte)255;
                image.Data[i + 3] = fill == 2 ? (byte)((x * 43 + y * 11) % 256) : (byte)255;
            }
            cases.Add((name, image));
        }
        foreach (var (name, image) in cases)
        {
            File.WriteAllBytes(Path.Combine(folder, name + ".rgba"), image.Data);
            S53aSameHash(reference, name + ".rgba", image.Data, name + " reference input");
            var prepared = BgPreprocess.Prepare(image.Data, image.Width, image.Height);
            S53aSameHash(reference, name + ".rgb1024", prepared.ResizedRgb, name + " RGB");
            S53aSameHash(reference, name + ".tensor", FloatBits(prepared.Tensor), name + " tensor");
            bool notified = false;
            var result = BgWorkerRunner.Run(model, prepared.Tensor, image.Width, image.Height, NewDir("s51d-worker"),
                [worker], () => notified = true, CancellationToken.None,
                captureModel: Path.Combine(folder, name + ".csharp.model"));
            True(notified, name + " inference progress");
            S53aSameHash(reference, name + ".model", File.ReadAllBytes(Path.Combine(folder, name + ".csharp.model")), name + " model float32 bits");
            S53aSameHash(reference, name + ".mask", result.Alpha, name + " mask");
        }
    }

    private static void CompareBytes(string name, byte[] expected, byte[] actual)
    {
        Eq(expected.Length, actual.Length, name + " length");
        for (int i = 0; i < expected.Length; i++)
            if (expected[i] != actual[i]) Eq(expected[i], actual[i], name + " byte " + i);
    }

    private static void CompareFloats(string name, byte[] expected, float[] actual)
    {
        Eq(expected.Length, actual.Length * 4, name + " length");
        for (int i = 0; i < actual.Length; i++)
        {
            int bits = BinaryPrimitives.ReadInt32LittleEndian(expected.AsSpan(i * 4, 4));
            if (bits != BitConverter.SingleToInt32Bits(actual[i]))
                Eq(bits, BitConverter.SingleToInt32Bits(actual[i]), name + " value " + i);
        }
    }

    private static void T208BgWorkerErrors()
    {
        string model = Path.Combine(_repo, "models", "bg", "BiRefNet-general-bb_swin_v1_tiny-epoch_232.onnx");
        string worker = Path.Combine(AppContext.BaseDirectory, "DuplexScanPDF.BgWorker.exe");
        var tensor = BgPreprocess.Prepare(RgbaImage.Filled(7, 5, 123, 45, 67).Data, 7, 5).Tensor;
        string work = NewDir("s51d-errors");
        Eq("IMAGE_PIXEL_LIMIT", Throws<AlgoException>(() => BgWorkerRunner.Run(model, tensor, 8001, 1,
            work, [worker], () => { }, CancellationToken.None), "overlong image").Code, "8001 pixels refused");
        Eq("IMAGE_DATA_INVALID", Throws<AlgoException>(() => BgWorkerRunner.Run(model, [], 7, 5,
            work, [worker], () => { }, CancellationToken.None), "invalid input").Code, "invalid tensor refused");
        var missing = new RestoreBackgroundService(new BgModel(NewDir("s51d-no-model")), work,
            () => [worker], () => AlgoHost.BgMemoryBytes);
        Eq("BG_MODEL_MISSING", Throws<AlgoException>(() => missing.Remove(RgbaImage.Filled(7, 5, 1, 2, 3),
            () => { }, CancellationToken.None), "missing model").Code, "missing model refused");
        Eq("BG_MEMORY_LOW", Throws<AlgoException>(() => BgWorkerRunner.Run(model, tensor, 7, 5,
            work, [worker], () => { }, CancellationToken.None, memoryLimit: 64L * 1024 * 1024),
            "job memory cap").Code, "job memory cap returns BG_MEMORY_LOW");
        True(!Directory.EnumerateFileSystemEntries(work).Any(), "failed worker cleans staging");

        string gates = NewDir("s51d-cancel-gates");
        string cancelWork = NewDir("s51d-cancel-work");
        File.WriteAllText(Path.Combine(gates, "load"), "");
        using var cancelled = new CancellationTokenSource();
        using var inference = new ManualResetEventSlim();
        var call = Task.Run(() => BgWorkerRunner.Run(model, tensor, 7, 5, cancelWork,
            [worker, "--fake-gates", gates], inference.Set, cancelled.Token));
        True(inference.Wait(TimeSpan.FromSeconds(10)), "fake worker reached inference");
        int pid = int.Parse(File.ReadAllText(Path.Combine(gates, "pid")));
        cancelled.Cancel();
        Throws<OperationCanceledException>(() => call.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult(),
            "cancel active native inference");
        bool exited;
        try { using var process = Process.GetProcessById(pid); exited = process.HasExited; }
        catch (ArgumentException) { exited = true; }
        True(exited && !Directory.EnumerateFileSystemEntries(cancelWork).Any(), "cancellation stops worker and clears staging");
    }
}
