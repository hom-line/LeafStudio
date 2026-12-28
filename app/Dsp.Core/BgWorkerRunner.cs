using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DuplexScanPDF.Dsp;

/// <summary>One background inference in a disposable, memory-limited child process.</summary>
public static class BgWorkerRunner
{
    public sealed record Result(byte[] Alpha, long PeakBytes, int ProcessId);

    public static Result Run(string model, float[] tensor, int width, int height, string sessionBase,
        IReadOnlyList<string>? command, Action onInference, CancellationToken cancellation,
        long memoryLimit = AlgoHost.BgMemoryBytes, string? captureModel = null)
    {
        cancellation.ThrowIfCancellationRequested();
        if (Math.Max(width, height) > 8000) throw new AlgoException("IMAGE_PIXEL_LIMIT");
        if (width < 1 || height < 1 || tensor.Length != 3 * 1024 * 1024)
            throw new AlgoException("IMAGE_DATA_INVALID");
        if (command is null || command.Count == 0 || !File.Exists(command[0]))
            throw new AlgoException("BG_MODEL_MISSING");
        sessionBase = Path.GetFullPath(sessionBase);
        Directory.CreateDirectory(sessionBase);
        string root = Path.Combine(sessionBase, "bg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string input = Path.Combine(root, "tensor.bin"), output = Path.Combine(root, "mask.bin");
            File.WriteAllBytes(input, MemoryMarshal.AsBytes<float>(tensor).ToArray());
            cancellation.ThrowIfCancellationRequested();
            var start = new ProcessStartInfo(command[0])
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = root,
            };
            foreach (string arg in command.Skip(1)) start.ArgumentList.Add(arg);
            foreach (string arg in new[] { "--run", model, input, width.ToString(), height.ToString(), output })
                start.ArgumentList.Add(arg);
            if (captureModel is not null)
            {
                start.ArgumentList.Add("--capture-model");
                start.ArgumentList.Add(captureModel);
            }
            using var process = new Process { StartInfo = start };
            try { if (!process.Start()) throw new AlgoException("BG_MASK_INVALID"); }
            catch (Exception e) when (e is not OperationCanceledException)
            { throw new AlgoException("BG_MASK_INVALID"); }
            WorkerJob assigned;
            try { assigned = new WorkerJob(process, memoryLimit); }
            catch
            {
                try { process.Kill(); process.WaitForExit(); } catch { }
                throw new AlgoException("BG_MEMORY_LOW");
            }
            using var job = assigned;
            using var stop = cancellation.Register(() => { try { job.Dispose(); process.Kill(); } catch { } });
            int pid = process.Id;
            var stderr = process.StandardError.ReadToEndAsync();
            var stdout = Task.Run(() =>
            {
                string? line;
                while ((line = process.StandardOutput.ReadLine()) is not null)
                    if (line == "INFERENCE") onInference();
            });
            process.WaitForExit();
            stdout.GetAwaiter().GetResult();
            string error = stderr.GetAwaiter().GetResult().Trim();
            cancellation.ThrowIfCancellationRequested();
            long peak = job.PeakProcessMemoryBytes;
            if (process.ExitCode != 0)
                throw new AlgoException(error is "IMAGE_PIXEL_LIMIT" or "IMAGE_DATA_INVALID" or "BG_MODEL_MISSING" or
                    "BG_MEMORY_LOW" or "BG_MASK_INVALID" ? error : "BG_MASK_INVALID");
            byte[] alpha = File.ReadAllBytes(output);
            if (alpha.Length != checked(width * height)) throw new AlgoException("BG_MASK_INVALID");
            return new Result(alpha, peak, pid);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
