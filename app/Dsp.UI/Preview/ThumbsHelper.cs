using System.Diagnostics;
using System.Text;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Workspace;

namespace DuplexScanPDF.Shell.UI.Preview;

/// <summary>VW0b (W10 A): Windows' own thumbnail of a video or Office file, from the 縮圖幫手 (another process).</summary>
public interface IThumbsHelper : IDisposable
{
    /// <summary>The thumbnail, or null (none, the helper took too long, ended, or is not used any more). Never throws but
    /// for a cancel.</summary>
    Task<RawPixels?> Thumb(string path, int side, CancellationToken cancel);
}

/// <summary>A started helper: one request a line in, one answer a line out (tests give a pretend one).</summary>
public interface IThumbsProcess : IDisposable
{
    Task<string?> Ask(string line, CancellationToken cancel);
    bool Ended { get; }
}

/// <summary>VW0b (W10 A, B4 A, B5 A): <c>Leaf Studio Thumbs.exe</c>. Started on the first need, one picture at a time; each
/// one may take 5 s, else the helper is ended and that file shows its icon; after 60 s with nothing to do it is ended. When it
/// ended by itself 3 times, it is not started again until Leaf starts again. Every picture is written to a new file in
/// <paramref name="work"/> and read back here.</summary>
public sealed class ThumbsHelper : IThumbsHelper
{
    public static readonly TimeSpan PerPicture = TimeSpan.FromSeconds(5), Idle = TimeSpan.FromSeconds(60);
    public const int MaxFailures = 3;
    public const string ExeName = "Leaf Studio Thumbs.exe";

    private readonly Func<IThumbsProcess?> _start;
    private readonly string _work;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _one = new(1, 1);
    private IThumbsProcess? _process;
    private ITimer? _idle;
    private int _failures;
    private bool _disposed;

    public ThumbsHelper(string work, Func<IThumbsProcess?>? start = null, TimeProvider? clock = null)
    {
        _work = work;
        _start = start ?? (() => ThumbsProcess.Start(Path.Combine(AppContext.BaseDirectory, ExeName)));
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>The helper ended by itself or took too long this many times (tests).</summary>
    public int Failures => _failures;

    /// <summary>It is not started again (3 failures).</summary>
    public bool GivenUp => _failures >= MaxFailures;

    /// <summary>A helper is running now (tests).</summary>
    public bool Running => _process is { Ended: false };

    public async Task<RawPixels?> Thumb(string path, int side, CancellationToken cancel)
    {
        if (_disposed || GivenUp) return null;
        await _one.WaitAsync(cancel).ConfigureAwait(false);
        string? output = null;
        try
        {
            if (_disposed || GivenUp) return null;
            _idle?.Dispose();
            if (_process is null || _process.Ended)
            {
                _process?.Dispose();
                _process = _start();
                if (_process is null)
                {
                    _failures = MaxFailures;          // no helper program: icons only
                    return null;
                }
            }
            Directory.CreateDirectory(_work);
            output = Path.Combine(_work, Guid.NewGuid().ToString("N") + ".lth");
            using var timeout = new CancellationTokenSource(PerPicture, _clock);
            using var both = CancellationTokenSource.CreateLinkedTokenSource(cancel, timeout.Token);
            string? answer;
            try { answer = await _process.Ask(side + "\t" + path + "\t" + output, both.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { answer = null; }
            catch (OperationCanceledException)
            {
                End();          // the answer would come after the next question
                throw;
            }
            if (answer is null)
            {
                _failures++;
                End();
                return null;
            }
            return answer == "ok" ? Read(output) : null;
        }
        finally
        {
            if (output is not null) try { File.Delete(output); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            if (!_disposed && _process is not null) _idle = _clock.CreateTimer(_ => Stop(), null, Idle, Timeout.InfiniteTimeSpan);
            _one.Release();
        }
    }

    private async void Stop()
    {
        try
        {
            await _one.WaitAsync().ConfigureAwait(false);
            try { End(); }
            finally { _one.Release(); }
        }
        catch (ObjectDisposedException) { }
    }

    private void End()
    {
        _process?.Dispose();
        _process = null;
    }

    /// <summary>"LTH1", width, height, premultiplied BGRA rows.</summary>
    internal static RawPixels? Read(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length < 12 || !bytes.AsSpan(0, 4).SequenceEqual("LTH1"u8)) return null;
            int w = BitConverter.ToInt32(bytes, 4), h = BitConverter.ToInt32(bytes, 8);
            if (w < 1 || h < 1 || w > 4096 || h > 4096 || bytes.Length != 12 + w * h * 4) return null;
            return new RawPixels(bytes[12..], w, h);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _idle?.Dispose();
        End();
    }
}

/// <summary>The real helper process, in a Job Object that ends it with Leaf Studio.</summary>
internal sealed class ThumbsProcess : IThumbsProcess
{
    private readonly Process _process;
    private readonly WorkerJob? _job;

    private ThumbsProcess(Process process, WorkerJob? job)
    {
        _process = process;
        _job = job;
    }

    public static ThumbsProcess? Start(string exe)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(exe)) return null;
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = false, StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = new UTF8Encoding(false),
            WorkingDirectory = AppContext.BaseDirectory,
        };
        Process? process = null;
        try
        {
            process = Process.Start(start);
            if (process is null) return null;
            return new ThumbsProcess(process, WorkerJob.EndWithLeaf(process));
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            try { process?.Kill(); } catch (InvalidOperationException) { }
            process?.Dispose();
            return null;
        }
    }

    public bool Ended
    {
        get
        {
            try { return _process.HasExited; }
            catch (InvalidOperationException) { return true; }
        }
    }

    public async Task<string?> Ask(string line, CancellationToken cancel)
    {
        try
        {
            await _process.StandardInput.WriteLineAsync(line.AsMemory(), cancel).ConfigureAwait(false);
            await _process.StandardInput.FlushAsync(cancel).ConfigureAwait(false);
            return await _process.StandardOutput.ReadLineAsync(cancel).ConfigureAwait(false);
        }
        catch (IOException) { return null; }
        catch (ObjectDisposedException) { return null; }
    }

    public void Dispose()
    {
        try
        {
            if (!_process.HasExited) _process.Kill();
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        _job?.Dispose();
        _process.Dispose();
    }
}
