using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace DuplexScanPDF.Shell.UI.Workspace;

public partial class PageCanvas
{
    private sealed class PatchPicture
    {
        internal int Viewers;
        internal Bitmap? Bitmap;
        internal event Action? Ready;
        internal void SetBitmap(Bitmap? bitmap)
        {
            Bitmap = bitmap;
            Ready?.Invoke();
        }

        internal void Subscribe(Action refresh) => Ready += refresh;
        internal void Unsubscribe(Action refresh) => Ready -= refresh;
    }

    // ② and ③ can hold the same page. Share the one decoded copy counted by the store for each immutable PNG.
    private static readonly Dictionary<string, PatchPicture> SharedPatchPictures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PatchPicture> _patchPictures = new(StringComparer.OrdinalIgnoreCase);

    private Bitmap? GetPatchPicture(string path)
    {
        if (_patchPictures.TryGetValue(path, out var current)) return current.Bitmap;
        if (!SharedPatchPictures.TryGetValue(path, out var entry))
        {
            entry = new PatchPicture();
            SharedPatchPictures.Add(path, entry);
            _ = LoadPatchPicture(path, entry);
        }
        _patchPictures.Add(path, entry);
        entry.Viewers++;
        entry.Subscribe(InvalidateVisual);
        return entry.Bitmap;
    }

    private static async Task LoadPatchPicture(string path, PatchPicture entry)
    {
        var bitmap = await Task.Run(() =>
        {
            try
            {
                using var stream = File.OpenRead(path);
                return new Bitmap(stream);
            }
            catch (Exception)
            {
                return null;
            }
        }).ConfigureAwait(false);
        Dispatcher.UIThread.Post(() =>
        {
            if (entry.Viewers == 0) bitmap?.Dispose();
            else entry.SetBitmap(bitmap);
        });
    }

    private void ReleasePatchPicturesExcept(string? pageUid)
    {
        if (_patchPictures.Count == 0) return;
        var wanted = _objects.Where(o => o.IsPatch && o.PageUid == pageUid).Select(o => o.Path)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, entry) in _patchPictures.ToArray())
        {
            if (wanted.Contains(path)) continue;
            _patchPictures.Remove(path);
            entry.Unsubscribe(InvalidateVisual);
            if (--entry.Viewers != 0) continue;
            SharedPatchPictures.Remove(path);
            entry.Bitmap?.Dispose();
        }
    }
}
