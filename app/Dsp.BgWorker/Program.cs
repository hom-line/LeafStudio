using System.Runtime.InteropServices;
using DuplexScanPDF.Imaging.Enhance;

namespace DuplexScanPDF.BgWorker;

/// <summary>S5.1d (D1 A): one background removal per process (--run), started by BgWorkerRunner in its own Job Object.
/// --fake-bg, --fake-gates and --probe-* are test entry points; Leaf itself only ever passes --run.</summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        bool captureModel = args.Length >= 8 && args[^2] == "--capture-model";
        int coreLength = args.Length - (captureModel ? 2 : 0);
        if (coreLength >= 6 && args[coreLength - 6] == "--run")
        {
            bool fakeGated = coreLength == 8 && args[0] == "--fake-gates";
            bool fake = fakeGated || (coreLength == 7 && args[0] == "--fake-bg");
            if (coreLength != 6 && !fake) return 2;
            try
            {
                string model = args[coreLength - 5], input = args[coreLength - 4], output = args[coreLength - 1];
                int width = int.Parse(args[coreLength - 3]), height = int.Parse(args[coreLength - 2]);
                if (width < 1 || height < 1 || Math.Max(width, height) > 8000)
                    throw new InvalidDataException("IMAGE_PIXEL_LIMIT");
                if (!File.Exists(model)) throw new InvalidDataException("BG_MODEL_MISSING");
                byte[] alpha;
                if (fake)
                {
                    string? gates = fakeGated ? args[1] : null;
                    if (gates is not null)
                    {
                        while (!File.Exists(Path.Combine(gates, "load"))) Thread.Sleep(20);
                        File.WriteAllText(Path.Combine(gates, "pid"), Environment.ProcessId.ToString());
                    }
                    Console.WriteLine("INFERENCE");
                    if (gates is not null)
                        while (!File.Exists(Path.Combine(gates, "finish"))) Thread.Sleep(20);
                    alpha = new byte[checked(width * height)];
                    for (int y = 0; y < height; y++) Array.Fill(alpha, (byte)255, y * width + width / 2, width - width / 2);
                }
                else
                {
                    byte[] bytes = File.ReadAllBytes(input);
                    if (bytes.Length != 3 * 1024 * 1024 * sizeof(float))
                        throw new InvalidDataException("IMAGE_DATA_INVALID");
                    float[] tensor = MemoryMarshal.Cast<byte, float>(bytes).ToArray();
                    float[] values = BgInference.Run(model, tensor, () => Console.WriteLine("INFERENCE"));
                    if (captureModel) File.WriteAllBytes(args[^1], MemoryMarshal.AsBytes<float>(values).ToArray());
                    alpha = BgPostprocess.ToAlpha(values, width, height);
                }
                File.WriteAllBytes(output, alpha);
                return 0;
            }
            catch (OutOfMemoryException) { Console.Error.WriteLine("BG_MEMORY_LOW"); return 1; }
            catch (InvalidDataException error)
            {
                Console.Error.WriteLine(error.Message is "IMAGE_PIXEL_LIMIT" or "IMAGE_DATA_INVALID" or "BG_MODEL_MISSING" or "BG_MASK_INVALID"
                    ? error.Message : "BG_MASK_INVALID");
                return 1;
            }
            catch (Exception error) when (error.Message.Contains("allocat", StringComparison.OrdinalIgnoreCase) ||
                error.Message.Contains("bad_alloc", StringComparison.OrdinalIgnoreCase) ||
                error.Message.Contains("out of memory", StringComparison.OrdinalIgnoreCase) ||
                error.Message.Contains("not enough memory", StringComparison.OrdinalIgnoreCase))
            { Console.Error.WriteLine("BG_MEMORY_LOW"); return 1; }
            catch (Exception) { Console.Error.WriteLine("BG_MASK_INVALID"); return 1; }
        }
        if (args.Length == 4 && args[0] == "--probe-inference")
        {
            byte[] bytes = File.ReadAllBytes(args[2]);
            float[] tensor = MemoryMarshal.Cast<byte, float>(bytes).ToArray();
            float[] output = BgInference.Run(args[1], tensor, () => Console.WriteLine("INFERENCE"));
            File.WriteAllBytes(args[3], MemoryMarshal.AsBytes<float>(output).ToArray());
            return 0;
        }
        if (args.Length == 5 && args[0] == "--probe-postprocess")
        {
            float[] output = MemoryMarshal.Cast<byte, float>(File.ReadAllBytes(args[1])).ToArray();
            byte[] alpha = BgPostprocess.ToAlpha(output, int.Parse(args[2]), int.Parse(args[3]));
            File.WriteAllBytes(args[4], alpha);
            return 0;
        }
        return 2;
    }
}
