using Avalonia.Media.Imaging;
using DuplexScanPDF.Shell.UI.Preview;
using DuplexScanPDF.Shell.UI.Workspace;

namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>VW0b (W9 A, B1 A, B3 A): the pictures of the preview pane, the 詳細資料窗格 and 大圖示 come from the preview service.
/// A file in a project folder goes through the project's checks first (permission, not changed since listed); a project's
/// files and references are kept on disk, others in memory only.</summary>
public sealed partial class ExplorerViewModel
{
    /// <summary>Whether the pictures come from the preview service (else from the page's thumbnail cache, as before; tests).</summary>
    public bool HasPreviews => _s.Previews is not null;

    internal ExplorerServices Services => _s;

    /// <summary>The picture of <paramref name="item"/>, at most <paramref name="side"/> pixels (<see cref="PreviewService.Thumb"/>,
    /// <see cref="PreviewService.Pane"/>); null: its icon. Starts on the UI thread and ends there.</summary>
    public async Task<Bitmap?> Picture(ExplorerItem item, int side, CancellationToken cancel = default)
    {
        if (_s.Previews is not { } previews || item.IsFolder || PreviewService.KindOf(item.FullPath) is null) return null;
        var scope = Scope;
        try
        {
            var ask = new PreviewAsk(item.FullPath, item.Length, item.ModifiedUtc, side);
            var raw = previews.TryGet(ask);
            if (raw is null)
            {
                var asked = await Task.Run(() => AskOf(scope, item, side), cancel);
                if (asked is null) return null;
                raw = await previews.Get(asked, cancel);
            }
            return raw is null || cancel.IsCancellationRequested ? null : PagePixels.ToBitmap(raw);
        }
        catch (OperationCanceledException) { return null; }
    }

    /// <summary>Off the UI thread: the project's checks, then whose picture it is (B1 A).</summary>
    private PreviewAsk? AskOf(ExplorerScope? scope, ExplorerItem item, int side)
    {
        if (scope?.RootOf(item.FullPath) is { } root && _s.Projects is { } projects && !projects.MayPreview(root, item)) return null;
        var owner = _s.Projects?.PreviewOwner(item.FullPath);
        return new PreviewAsk(item.FullPath, item.Length, item.ModifiedUtc, side, owner?.Project, owner?.Asset);
    }
}
