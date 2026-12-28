using Avalonia;
using Avalonia.Threading;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Imaging;

namespace DuplexScanPDF.Shell.UI.Restore;

internal sealed record RestoreBackgroundEdit(RestoreSource Source, RestoreDoc? Doc, Quad? Corners,
    RgbaImage Original, BackgroundMask Mask, RgbaImage Preview, RgbaImage TransparentPreview)
{
    // The same edit can be reopened from a new page while its last brush batch is finishing.
    internal Task BrushSettled { get; set; } = Task.CompletedTask;
}

public sealed partial class RestoreViewModel
{
    internal RestoreBackgroundService? BackgroundService { get; set; }
    internal bool? BackgroundModelReady { get; private set; }
    internal bool BackgroundVisible { get; private set; }
    internal RestoreBackgroundEdit? BackgroundEdit { get; private set; }
    internal string? BackgroundOutput { get; private set; }
    internal bool BackgroundUsesSource { get; private set; }
    private bool _checkingBackgroundModel;
    private long _backgroundTargetVersion;
    private Task _backgroundRemoval = Task.CompletedTask;
    internal bool BackgroundRemovalInProgress => !_backgroundRemoval.IsCompleted;

    internal async Task CheckBackgroundModel()
    {
        var service = BackgroundService;
        if (service is null || _checkingBackgroundModel) return;
        _checkingBackgroundModel = true;
        try
        {
            bool ready = await Task.Run(() => service.IsInstalled(CancellationToken.None));
            if (_disposed) return;
            BackgroundModelReady = ready;
            Raise(nameof(BackgroundModelReady));
        }
        finally { _checkingBackgroundModel = false; }
    }

    private RestoreDoc? BackgroundDoc => BackgroundUsesSource ? null : SelectedDoc;

    internal bool HasBackgroundEdit => BackgroundEdit is { } edit && ReferenceEquals(edit.Source, SelectedSource) &&
        ReferenceEquals(edit.Doc, BackgroundDoc) && edit.Corners == BackgroundDoc?.Corners;

    internal async Task<bool> OpenBackgroundEdit()
    {
        if (Busy || !HasBackgroundEdit || BackgroundEdit is not { } edit) return false;
        long target = _backgroundTargetVersion;
        await edit.BrushSettled;
        if (Busy || _disposed || _away || target != _backgroundTargetVersion || !ReferenceEquals(edit, BackgroundEdit))
            return false;
        ClearPending();
        BackgroundVisible = true;
        Raise(nameof(BackgroundVisible));
        return true;
    }

    internal bool CloseBackgroundEdit()
    {
        if (!BackgroundVisible) return false;
        BackgroundVisible = false;
        Raise(nameof(BackgroundVisible));
        return true;
    }

    private void SelectBackgroundTarget(bool sourceRow)
    {
        if (BackgroundUsesSource == sourceRow) return;
        BackgroundUsesSource = sourceRow;
        ResetBackgroundTarget();
        Raise(nameof(BackgroundUsesSource));
    }

    private void ResetBackgroundTarget()
    {
        _ = CancelBackgroundRemoval();
        CloseBackgroundEdit();
    }

    internal Task CancelBackgroundRemoval()
    {
        _backgroundTargetVersion++;
        if (BackgroundRemovalInProgress) _cancel?.Cancel();
        return _backgroundRemoval;
    }

    internal async Task<bool> RemoveBackground()
    {
        if (_disposed || _away || Busy || BackgroundService is not { } service || BackgroundModelReady != true ||
            SelectedSource is not { } source) return false;
        var doc = BackgroundDoc;
        var corners = doc?.Corners;
        var geometry = doc?.GeometryCorners == corners ? doc?.Geometry : null;
        long target = _backgroundTargetVersion;
        bool TargetIsCurrent() => !_disposed && !_away && target == _backgroundTargetVersion;
        _backgroundRemoval = Background("restore.bg.checking", cancel =>
        {
            void Report(string key) => Dispatcher.UIThread.Post(() =>
            {
                if (TargetIsCurrent() && Busy && !cancel.IsCancellationRequested) Status = T(key);
            });
            cancel.ThrowIfCancellationRequested();
            var original = corners is { } quad ? geometry ?? Perspective.Straighten(source.Image, quad, cancel) : source.Image;
            var removal = service.Remove(original, () => Report("restore.bg.inference"), cancel, () => Report("restore.bg.loading"));
            var preview = original.Reduce(PreviewSide, out _);
            var transparent = preview.Clone();
            UpdateBackgroundPixels(removal.Mask, transparent, new(0, 0, transparent.Width, transparent.Height), cancel);
            return new RestoreBackgroundEdit(source, doc, corners, original, removal.Mask, preview, transparent);
        }, result =>
        {
            if (!TargetIsCurrent() || corners != BackgroundDoc?.Corners) return;
            ClearPending();
            BackgroundEdit = result;
            BackgroundVisible = true;
            Status = T("restore.bg.ready");
        });
        await _backgroundRemoval;
        return TargetIsCurrent();
    }

    internal static void UpdateBackgroundPixels(BackgroundMask mask, RgbaImage preview, RepairRect area,
        CancellationToken cancel = default, PixelSize? previewSize = null, PixelPoint offset = default)
    {
        var size = previewSize ?? new PixelSize(preview.Width, preview.Height);
        for (int y = area.Y; y < area.Y + area.Height; y++)
        {
            cancel.ThrowIfCancellationRequested();
            int sourceY = (int)((long)(y + offset.Y) * mask.Height / size.Height);
            for (int x = area.X; x < area.X + area.Width; x++)
            {
                int sourceX = (int)((long)(x + offset.X) * mask.Width / size.Width);
                preview.Data[(y * preview.Width + x) * 4 + 3] = mask.FeatheredAlpha(sourceX, sourceY);
            }
        }
    }

    internal async Task ExportBackground(string folder)
    {
        if (Busy || !BackgroundVisible || !HasBackgroundEdit || BackgroundEdit is not { } edit) return;
        await edit.BrushSettled;
        if (Busy || !BackgroundVisible || !ReferenceEquals(edit, BackgroundEdit)) return;
        string stem = edit.Source.Stem + (edit.Doc is { } doc ? $"_doc{doc.Number}" : "") + "_bg";
        await Background("restore.status.exporting", cancel =>
            RestoreBackgroundService.Export(edit.Original, edit.Mask, folder, stem, cancel), path =>
        {
            BackgroundOutput = path;
            Status = F("restore.status.exported", 1, folder);
        }, acceptAfterCancel: true);
    }
}
