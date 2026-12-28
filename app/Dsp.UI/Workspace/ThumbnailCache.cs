using Avalonia.Media.Imaging;
using Avalonia.Threading;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;

namespace DuplexScanPDF.Shell.UI.Workspace;

/// <summary>Thumbnails of pages, made off the UI thread and kept in memory only (never written to disk).
/// A picture page is decoded and reduced with the same checks as a source picture (format by content, pixel limit);
/// a PDF page is rendered by the engine. A page that cannot be drawn gives null (the grid shows its label).</summary>
public sealed class ThumbnailCache : IDisposable
{
    /// <summary>Longest side of a thumbnail in pixels.</summary>
    public const int Side = 160;

    private readonly Func<IPdfEngine?> _engine;
    private readonly Func<AlgoHost?> _algo;

    private readonly object _gate = new();
    private readonly Dictionary<CacheKey, Bitmap> _ready = new();
    private readonly Dictionary<CacheKey, Task<Bitmap?>> _inFlight = new();
    private readonly SemaphoreSlim _semaphore = new(2, 2);
    private bool _disposed;

    private sealed record CacheKey(string Path, int PdfPage, int Rotation, bool MirrorH, bool MirrorV);

    private static CacheKey KeyFor(PageItem p) =>
        new(Path.GetFullPath(p.Path).ToUpperInvariant(), p.PdfPage, ((p.PageRotation % 360 + 360) % 360), p.MirrorH, p.MirrorV);

    public ThumbnailCache(Func<IPdfEngine?> engine, Func<AlgoHost?> algo)
    {
        _engine = engine;
        _algo = algo;
    }

    /// <summary>The thumbnail when it is already made, else null (and nothing is started).</summary>
    public Bitmap? TryGet(PageItem page)
    {
        lock (_gate)
        {
            if (_disposed) return null;
            return _ready.TryGetValue(KeyFor(page), out var bmp) ? bmp : null;
        }
    }

    /// <summary>Makes the thumbnail in the background (once per page; the key is the file, the PDF page number,
    /// the rotation and the mirroring, so copies of a page share it). Completes on the UI thread. Never throws.</summary>
    public Task<Bitmap?> Get(PageItem page)
    {
        if (_disposed) return Task.FromResult<Bitmap?>(null);
        var key = KeyFor(page);
        lock (_gate)
        {
            if (_ready.TryGetValue(key, out var bmp))
            {
                return Task.FromResult<Bitmap?>(bmp);
            }
            if (_inFlight.TryGetValue(key, out var running))
            {
                return running;
            }
            var task = ProcessAsync(page, key);
            _inFlight[key] = task;
            return task;
        }
    }

    /// <summary>How many thumbnails are in the cache now.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _ready.Count;
            }
        }
    }

    public void Dispose()
    {
        List<Bitmap> toDispose;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            toDispose = _ready.Values.ToList();
            _ready.Clear();
            _inFlight.Clear();
        }

        foreach (var bmp in toDispose)
        {
            try { bmp.Dispose(); } catch { }
        }
        _semaphore.Dispose();
    }

    private async Task<Bitmap?> ProcessAsync(PageItem page, CacheKey key)
    {
        try
        {
            await _semaphore.WaitAsync();
        }
        catch
        {
            return null;
        }

        try
        {
            if (_disposed) return null;
            var raw = await Task.Run(() => PagePixels.FromPage(page, Side, _engine, _algo));
            if (raw is null || _disposed) return null;

            Bitmap? bitmap = null;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_disposed) return;
                try
                {
                    var wb = PagePixels.ToBitmap(raw);
                    bitmap = wb;
                    lock (_gate)
                    {
                        if (!_disposed)
                        {
                            _ready[key] = bitmap;
                        }
                        else
                        {
                            bitmap.Dispose();
                            bitmap = null;
                        }
                    }
                }
                catch
                {
                    bitmap?.Dispose();
                    bitmap = null;
                }
            });
            return bitmap;
        }
        catch
        {
            return null;
        }
        finally
        {
            lock (_gate)
            {
                _inFlight.Remove(key);
            }
            try
            {
                _semaphore.Release();
            }
            catch { }
        }
    }
}
