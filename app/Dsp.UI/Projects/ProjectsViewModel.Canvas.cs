using DuplexScanPDF.Shell.UI.Explorer;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>Spec _handoff/CANVAS_PREVIEW_SPEC_zh_TW.md (P1-P5 A): the 畫布（預覽） tab, an experiment of V1.0.0 that is off
/// unless turned on in 設定 › 實驗功能. Read only: nothing is saved, no file or database is changed.</summary>
public sealed partial class ProjectsViewModel
{
    /// <summary>P1 A: the 畫布（預覽） tab (shown after 檔案; numbered last so the other tabs keep their numbers).</summary>
    public const int CanvasTab = 4;

    private CancellationTokenSource? _canvasBuild;

    /// <summary>What the tab draws (null: not built yet, or no project).</summary>
    public CanvasPreviewTree? Canvas { get; private set; }

    /// <summary>The folder drawn alone (null: the whole project).</summary>
    public string? CanvasFocus { get; private set; }

    /// <summary>The lines from each item to the one it is in are drawn.</summary>
    public bool CanvasLines { get; private set; } = true;

    public bool CanvasBuilding { get; private set; }

    /// <summary>How many times the tree was built (tests).</summary>
    public int CanvasBuilt { get; private set; }

    public void SetCanvasLines(bool on)
    {
        if (CanvasLines == on) return;
        CanvasLines = on;
        Notify();
    }

    /// <summary>Builds the tree again from the folders as they are now (重新整理). Off the UI thread; a newer build wins.</summary>
    public async Task LoadCanvas()
    {
        _canvasBuild?.Cancel();
        if (Project is not { } p || Content is not { } c)
        {
            Canvas = null;
            Notify();
            return;
        }
        var cancel = new CancellationTokenSource();
        _canvasBuild = cancel;
        var id = p.Id;
        string name = p.Name, focus = CanvasFocus ?? "", notesLabel = T("projects.canvas.notes");
        var roots = c.Roots.Select(r => r.Path).ToList();
        var notes = c.Notes.Select(n => (n.Id.Value, n.Title)).ToList();
        CanvasBuilding = true;
        Notify();
        try
        {
            var tree = await Task.Run(() => CanvasPreview.Build(name, roots, notes, focus.Length == 0 ? null : focus, notesLabel, cancel.Token), cancel.Token);
            if (cancel.IsCancellationRequested || Project?.Id != id) return;
            Canvas = tree;
            CanvasBuilt++;
        }
        catch (OperationCanceledException) { return; }
        finally
        {
            if (_canvasBuild == cancel)
            {
                CanvasBuilding = false;
                _canvasBuild = null;
            }
        }
        Notify();
    }

    /// <summary>P4 A: a double click. A file opens as in the 檔案總管 (the 工作台's viewers, else Windows); a note opens in
    /// 文件筆記; a folder is drawn alone.</summary>
    public async Task ActivateCanvas(Guid item)
    {
        if (Canvas?.Items.FirstOrDefault(i => i.Id == item) is not { } it) return;
        switch (it.Kind)
        {
            case "file" when it.Path is { } path:
                if (ExplorerLister.ItemAt(path) is { } file) await Files.Open(file);
                else await Say("projects.canvas.gone");
                break;
            case "note" when it.Note is { } note:
                if (Content?.Notes.FirstOrDefault(n => n.Id.Value == note) is { } info)
                {
                    SetTab(2);
                    await OpenNoteAsync(info);
                }
                break;
            case "root" or "folder" when it.Path is { } folder && !string.Equals(folder, CanvasFocus, StringComparison.OrdinalIgnoreCase):
                if (!Directory.Exists(folder))
                {
                    await Say("projects.canvas.gone");
                    break;
                }
                CanvasFocus = it.Path;
                await LoadCanvas();
                break;
        }
    }

    /// <summary>回到整個專案.</summary>
    public Task CanvasWhole()
    {
        if (CanvasFocus is null) return Task.CompletedTask;
        CanvasFocus = null;
        return LoadCanvas();
    }

    /// <summary>Another project, or the tab left: what was drawn goes.</summary>
    private void ClearCanvas()
    {
        _canvasBuild?.Cancel();
        _canvasBuild = null;
        Canvas = null;
        CanvasFocus = null;
        CanvasBuilding = false;
    }
}
