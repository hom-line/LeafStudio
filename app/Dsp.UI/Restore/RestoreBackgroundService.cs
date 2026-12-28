using System.Diagnostics;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Imaging.Enhance;

namespace DuplexScanPDF.Shell.UI.Restore;

internal sealed record BackgroundRemoval(BackgroundMask Mask, TimeSpan Elapsed, long PeakBytes, int WorkerPid);

/// <summary>Staging and lifetime of a single local background-removal call.</summary>
internal sealed class RestoreBackgroundService(BgModel model, string sessionBase, Func<IReadOnlyList<string>?> locate,
    Func<long>? availableMemory = null, bool nativeCommandForTests = false)
{
    internal const int MaxSide = 8000;
    private static readonly SemaphoreSlim Running = new(1, 1);

    public bool IsInstalled(CancellationToken cancellation)
    {
        using var verified = model.Verify(cancellation);
        return verified is not null;
    }

    public BackgroundRemoval Remove(RgbaImage source, Action onInference, CancellationToken cancellation,
        Action? onLoading = null)
    {
        if (Math.Max(source.Width, source.Height) > MaxSide) throw new AlgoException("IMAGE_PIXEL_LIMIT");
        Running.Wait(cancellation);
        try
        {
            using var verified = model.Verify(cancellation) ?? throw new AlgoException("BG_MODEL_MISSING");
            if (!AlgoHost.HasBackgroundMemory(availableMemory)) throw new AlgoException("BG_MEMORY_LOW");
            cancellation.ThrowIfCancellationRequested();
            onLoading?.Invoke();
            var stopwatch = Stopwatch.StartNew();
            BgPreparedInput prepared;
            try { prepared = BgPreprocess.Prepare(source.Data, source.Width, source.Height); }
            catch (ArgumentException) { throw new AlgoException("IMAGE_DATA_INVALID"); }
            var candidate = nativeCommandForTests ? locate() : null;
            string executable = Path.Combine(AppContext.BaseDirectory, "DuplexScanPDF.BgWorker.exe");
            IReadOnlyList<string> command = candidate is { Count: > 0 } &&
                string.Equals(Path.GetFileName(candidate[0]), "DuplexScanPDF.BgWorker.exe", StringComparison.OrdinalIgnoreCase)
                    ? candidate : [executable];
            var result = BgWorkerRunner.Run(verified.Path, prepared.Tensor, source.Width, source.Height,
                sessionBase, command, onInference, cancellation);
            cancellation.ThrowIfCancellationRequested();
            stopwatch.Stop();
            var mask = new BackgroundMask(source.Width, source.Height, result.Alpha);
            return new(mask, stopwatch.Elapsed, result.PeakBytes, result.ProcessId);
        }
        finally { Running.Release(); }
    }

    public static string Export(RgbaImage source, BackgroundMask mask, string folder, string stem, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        string path = SafeOutput.FreeName(folder, stem, ".png");
        SafeOutput.WriteNew(path, stream =>
        {
            ImageIo.WriteBgPng(source, mask, stream, cancel);
            cancel.ThrowIfCancellationRequested();
        });
        return path;
    }
}
