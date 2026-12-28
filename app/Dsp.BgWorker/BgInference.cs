using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace DuplexScanPDF.BgWorker;

internal static class BgInference
{
    internal static float[] Run(string modelPath, float[] tensor, Action onInference)
    {
        using var options = new SessionOptions
        {
            IntraOpNumThreads = Math.Min(8, PhysicalCores()),
            EnableCpuMemArena = false,
        };
        using var session = new InferenceSession(modelPath, options);
        onInference();
        var input = new DenseTensor<float>(tensor, [1, 3, 1024, 1024]);
        using var result = session.Run([NamedOnnxValue.CreateFromTensor("input_image", input)], ["output_image"]);
        var output = result.Single().AsTensor<float>();
        if (!output.Dimensions.SequenceEqual([1, 1, 1024, 1024]))
            throw new InvalidDataException("BG_MASK_INVALID");
        return output.ToArray();
    }

    private static int PhysicalCores()
    {
        uint bytes = 0;
        GetLogicalProcessorInformationEx(0, IntPtr.Zero, ref bytes);
        if (bytes == 0) return 1;
        IntPtr memory = Marshal.AllocHGlobal(checked((int)bytes));
        try
        {
            if (!GetLogicalProcessorInformationEx(0, memory, ref bytes)) return 1;
            int cores = 0, offset = 0;
            while (offset < bytes)
            {
                int length = Marshal.ReadInt32(memory, offset + 4);
                if (length < 8 || offset + length > bytes) return 1;
                offset += length;
                cores++;
            }
            return Math.Max(1, cores);
        }
        finally { Marshal.FreeHGlobal(memory); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLogicalProcessorInformationEx(int relationship, IntPtr buffer, ref uint returnedLength);
}
