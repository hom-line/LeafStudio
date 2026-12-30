using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;

namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>VW0b (W11 A, B6 A, B7 A): what a drag out of the 檔案總管 carries. Two kinds: Leaf's own (<see cref="LeafFiles"/>,
/// JSON: each file's project, Leaf ID and full path; the 專案畫布 of VW1 reads it) and the ordinary file list (<see cref="DataFormat.File"/>)
/// that Windows' 檔案總管, Word or a browser read. Only 複製 is offered, so another program never moves a project's files away
/// past Leaf's checks.</summary>
public static class ExplorerDragOut
{
    /// <summary>Leaf's own kind of data.</summary>
    public static readonly DataFormat<string> LeafFiles = DataFormat.CreateStringApplicationFormat("leaf-files");

    /// <summary>B7 A: the only effect a drag out offers.</summary>
    public const DragDropEffects Allowed = DragDropEffects.Copy;

    /// <summary>One file in Leaf's data: <see cref="Project"/> and <see cref="Asset"/> are null outside every project.</summary>
    public sealed record LeafFile(string Path, bool Folder, string? Project, string? Asset);

    /// <summary>The data of a drag of <paramref name="items"/>. <paramref name="owner"/>: whose file each is (null: none are a project's);
    /// <paramref name="storage"/>: the window's files and folders (null: Leaf's data only). Off the UI thread.</summary>
    public static async Task<DataTransfer> Data(IReadOnlyList<ExplorerItem> items, Func<string, (string Project, string? Asset)?>? owner,
        IStorageProvider? storage)
    {
        var data = new DataTransfer();
        var leaf = new List<LeafFile>();
        foreach (var item in items)
        {
            var o = owner?.Invoke(item.FullPath);
            leaf.Add(new LeafFile(item.FullPath, item.IsFolder, o?.Project, o?.Asset));
            IStorageItem? s = storage is null ? null
                : item.IsFolder ? await storage.TryGetFolderFromPathAsync(item.FullPath).ConfigureAwait(false)
                : await storage.TryGetFileFromPathAsync(item.FullPath).ConfigureAwait(false);
            if (s is not null) data.Add(DataTransferItem.CreateFile(s));
        }
        data.Add(DataTransferItem.Create(LeafFiles, JsonSerializer.Serialize(leaf)));
        return data;
    }

    /// <summary>Leaf's own files in <paramref name="data"/> (null: not a drag from Leaf).</summary>
    public static IReadOnlyList<LeafFile>? Read(IDataTransfer data) =>
        data.TryGetValue(LeafFiles) is { } json ? JsonSerializer.Deserialize<List<LeafFile>>(json) : null;
}

public sealed partial class ExplorerPage
{
    private PointerPressedEventArgs? _pressArgs;
    private bool _draggingOut;

    /// <summary>B6 A: the pointer left the window while dragging: Windows' drag takes over, with both kinds of data. Inside
    /// the window everything stays as before (a folder takes a move, Ctrl a copy).</summary>
    private async void DragOutIfOutside(Point inWindow, IReadOnlyList<ExplorerItem> items)
    {
        if (_draggingOut || _pressArgs is not { } pressed || TopLevel.GetTopLevel(this) is not { } top) return;
        var size = top.Bounds.Size;
        if (inWindow.X >= 0 && inWindow.Y >= 0 && inWindow.X < size.Width && inWindow.Y < size.Height) return;
        _draggingOut = true;
        CancelDrag();
        try
        {
            var owner = _vm.Services.Projects is { } projects ? projects.PreviewOwner : (Func<string, (string, string?)?>?)null;
            var storage = top.StorageProvider;
            var data = await Task.Run(() => ExplorerDragOut.Data(items, owner, storage));
            await DragDrop.DoDragDropAsync(pressed, data, ExplorerDragOut.Allowed);
        }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException) { }
        finally
        {
            _draggingOut = false;
            _pressArgs = null;
        }
    }

    /// <summary>Tests: the data a drag out of <paramref name="items"/> carries.</summary>
    internal Task<DataTransfer> DragOutDataForTest(IReadOnlyList<ExplorerItem> items) =>
        ExplorerDragOut.Data(items, _vm.Services.Projects is { } projects ? projects.PreviewOwner : null, TopLevel.GetTopLevel(this)?.StorageProvider);

    /// <summary>Tests: whether a drag at <paramref name="inWindow"/> would leave the window.</summary>
    internal bool OutsideForTest(Point inWindow) => TopLevel.GetTopLevel(this) is { } top
        && !(inWindow.X >= 0 && inWindow.Y >= 0 && inWindow.X < top.Bounds.Width && inWindow.Y < top.Bounds.Height);
}
