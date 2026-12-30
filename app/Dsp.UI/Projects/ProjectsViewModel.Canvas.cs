extern alias leafcore;

using System.Globalization;
using Avalonia.Threading;
using DuplexScanPDF.Notes.Canvas;
using DuplexScanPDF.Shell.UI.Explorer;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>Spec _handoff/VW1_CANVAS_SKELETON_SPEC_zh_TW.md (C1-C10 A): the 畫布 tab, the 專案畫布 worked out from the project's
/// folders (<see cref="ProjectCanvas"/>). It is there when 設定 › 實驗功能 has it on (C1 A).
/// <para>Spec 3: the first time a project's canvas opens, its file IDs are made in the background (VW0 W1 A, at most 20,000);
/// while the tab is shown the project's folders are watched, and what changes there (in Leaf or in Windows) is drawn again,
/// cards that were renamed or moved keeping what the user changed about them. Files that are gone are grey cards.</para>
/// <para>C6 A: moving cards, folding and opening folders, hiding the lines and taking a gone file off are kept (only what was
/// changed, <c>dsp.canvas/2</c>, in Leaf's own folder, never the project's), with 100 steps of 復原. Saved in the background one
/// second after the last change, one save at a time for the whole program.</para></summary>
public sealed partial class ProjectsViewModel
{
    /// <summary>The 畫布 tab (shown after 檔案; numbered last so the other tabs keep their numbers).</summary>
    public const int CanvasTab = 4;
    public static readonly TimeSpan CanvasSaveDelay = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan CanvasWatchDelay = TimeSpan.FromMilliseconds(300);

    private static readonly SemaphoreSlim CanvasSaving = new(1, 1);

    private CancellationTokenSource? _canvasBuild;
    private CanvasChanges? _canvasChanges;
    private Guid _canvasOf;
    private IDisposable? _canvasWatch;
    private Timer? _canvasSaveTimer, _canvasWatchTimer;
    private bool _canvasHooked;
    private Task _canvasSaved = Task.CompletedTask;
    private IReadOnlyDictionary<string, Guid> _canvasAssets = new Dictionary<string, Guid>();
    private HashSet<string> _canvasKnown = new(StringComparer.Ordinal);

    /// <summary>VW0a (W3 A): the project watchers the 檔案總管 shares (null: none, the canvas is drawn again only when asked).</summary>
    public ProjectWatchers? CanvasWatchers { get; init; }
    /// <summary>VW0a (W1-W5 A): the projects' file IDs (null: none; cards are named by their paths).</summary>
    public FileIdKeeper? CanvasFileIds { get; init; }

    /// <summary>What the tab draws (null: not built yet, or no project).</summary>
    public CanvasLayout? Canvas { get; private set; }
    /// <summary>The lines are drawn (隱藏連線 off).</summary>
    public bool CanvasLines => _canvasChanges?.View.Lines ?? true;
    public bool CanvasBuilding { get; private set; }
    /// <summary>The project's file IDs are being made (正在整理檔案…).</summary>
    public bool CanvasSorting { get; private set; }
    /// <summary>How many times the canvas was worked out (tests).</summary>
    public int CanvasBuilt { get; private set; }
    public bool CanvasCanUndo => _canvasChanges?.CanUndo == true;
    public bool CanvasCanRedo => _canvasChanges?.CanRedo == true;
    /// <summary>C5 A: opening this folder would pass 5,000 cards; the page asks whether to fold others (its key).</summary>
    public string? CanvasRoomAsk { get; private set; }
    /// <summary>A card to bring to the middle and ring (在畫布中顯示); the page takes it.</summary>
    public string? CanvasFlash { get; private set; }
    /// <summary>The view saved last time, for the page to start from (null: 全部顯示).</summary>
    public CanvasView? CanvasSavedView { get; private set; }
    /// <summary>The project whose canvas is open (Guid.Empty: none).</summary>
    public Guid CanvasProject => _canvasOf;
    /// <summary>The changes, saved (tests).</summary>
    public Task CanvasSaved => _canvasSaved;

    public string? CanvasFile => _baseFolder is null || _canvasOf == Guid.Empty ? null
        : Path.Combine(_baseFolder, "canvas", _canvasOf.ToString("N"), "auto" + CanvasArchive.Extension);

    public string? TakeCanvasFlash()
    {
        var k = CanvasFlash;
        CanvasFlash = null;
        return k;
    }

    // ------------------------------------------------------------------ loading

    /// <summary>Works the canvas out again from the folders as they are now (重新整理). Off the UI thread; a newer one wins.</summary>
    public async Task LoadCanvas()
    {
        _canvasBuild?.Cancel();
        if (Project is not { } p || Content is not { } c)
        {
            Canvas = null;
            Notify();
            return;
        }
        var id = p.Id.Value;
        if (_canvasOf != id) OpenCanvasOf(id);
        var cancel = new CancellationTokenSource();
        _canvasBuild = cancel;
        CanvasBuilding = true;
        Notify();
        try
        {
            if (CanvasFileIds is { } ids && _service?.FileOps is { } files && !await Task.Run(() => files.HasAssets(p.Id)))
            {
                CanvasSorting = true;
                Notify();
                try { await ids.Build(id, cancel.Token); }
                finally { CanvasSorting = false; }
                if (cancel.IsCancellationRequested || Project?.Id.Value != id) return;
            }
            WatchCanvas(id, c.Roots.Select(r => r.Path).ToList());
            await FindMovedRefs();          // VW2b (D14 A): a moved original found again first
            if (cancel.IsCancellationRequested || _canvasChanges is null) return;
            var input = await CanvasInputNow(p.Name, c);
            var shape = CanvasShapeNow;
            var layout = await Task.Run(() => ProjectCanvas.Build(input, cancel.Token, shape: shape), cancel.Token);
            if (cancel.IsCancellationRequested || Project?.Id.Value != id || _canvasChanges is null) return;
            _canvasAssets = input.Assets;
            KeepByIds(layout);
            Canvas = ProjectCanvas.Arrange(layout, _canvasChanges.Now, CanvasShapeNow);
            _canvasKnown = layout.Cards.Select(k => k.Key).ToHashSet(StringComparer.Ordinal);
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

    private async Task<CanvasInput> CanvasInputNow(string name, leafcore::Leaf.Workspace.ProjectContent c)
    {
        var assets = new Dictionary<string, Guid>();
        var gone = new List<(Guid, string, bool)>();
        if (_service?.FileOps is { } files && await Task.Run(() => files.Assets(c.Overview.Project.Id)) is { Ok: true } all)
            foreach (var a in all.Value.Where(a => !a.IsReference))
            {
                if (a.State == "missing") gone.Add((a.Id, a.FullPath, a.Folder));
                else assets[ProjectCanvas.NormalPath(a.FullPath)] = a.Id;
            }
        return new CanvasInput(name, c.Roots.Select(r => (r.Id.Value, r.Path)).ToList(), c.Notes.Select(n => (n.Id.Value, n.Title)).ToList(),
            assets, gone, _canvasChanges!.Now, T("projects.canvas.notes"), _canvasKnown, _canvasChanges.Topics, _canvasChanges.Refs,
            T("projects.canvas.topics"), T("projects.canvas.inbox"));
    }

    /// <summary>A file that got its ID since it was changed: the change is kept by its ID now.</summary>
    private void KeepByIds(CanvasLayout layout)
    {
        var moves = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var card in layout.Cards)
            if (card.Asset is not null && card.Path is { } path && _canvasChanges!.Now.ContainsKey(ProjectCanvas.PathKey(path)))
                moves[ProjectCanvas.PathKey(path)] = card.Key;
        if (moves.Count == 0) return;
        _canvasChanges!.Rename(moves);
        ScheduleCanvasSave();
    }

    /// <summary>The project's saved changes (a file that cannot be read is kept aside and a new canvas begins).</summary>
    private void OpenCanvasOf(Guid project)
    {
        SaveCanvasNow();
        CloseCanvasWatch();
        _canvasOf = project;
        ForgetCanvasFinds();
        _canvasKnown = new HashSet<string>(StringComparer.Ordinal);
        _canvasChanges = new CanvasChanges();
        _canvasFileBack.Clear();
        _canvasFileAgain.Clear();
        ForgetCanvasQuestions();
        CanvasSavedView = null;
        if (CanvasFile is { } file && File.Exists(file))
        {
            try
            {
                var doc = CanvasArchive.Load(file).Document;
                if (doc.Format != CanvasArchive.FormatV2) throw new InvalidDataException("Not a project canvas.");
                _canvasChanges = CanvasChanges.From(doc);
                CanvasSavedView = doc.View;
            }
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                string aside = file + ".bad-" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
                try { File.Move(file, aside); } catch (Exception m) when (m is IOException or UnauthorizedAccessException) { aside = file; }
                SetMessage(string.Format(CultureInfo.CurrentCulture, T("projects.canvas.error.read"), aside));
            }
        }
    }

    // ------------------------------------------------------------------ watching (spec 3)

    private void WatchCanvas(Guid project, IReadOnlyList<string> roots)
    {
        if (CanvasWatchers is not { } w || _canvasWatch is not null || roots.Count == 0) return;
        _canvasWatch = w.Open(project, roots);
        if (_canvasHooked) return;
        w.Changed += OnCanvasFolders;
        _canvasHooked = true;
    }

    private void CloseCanvasWatch()
    {
        _canvasWatch?.Dispose();
        _canvasWatch = null;
    }

    private void OnCanvasFolders(Guid project, IReadOnlyList<ProjectChange> changes)
    {
        if (project != _canvasOf || _canvasWatch is null) return;
        _canvasWatchTimer ??= new Timer(_ => Dispatcher.UIThread.Post(() => _ = CanvasFoldersChanged()), null, Timeout.Infinite, Timeout.Infinite);
        _canvasWatchTimer.Change(CanvasWatchDelay, Timeout.InfiniteTimeSpan);
    }

    private async Task CanvasFoldersChanged()
    {
        if (_canvasWatch is null || Tab != CanvasTab) return;
        if (CanvasFileIds is { } ids) await ids.Idle;          // renames and moves found again first, so the cards keep their IDs
        await LoadCanvas();
    }

    // ------------------------------------------------------------------ what the user does (C6, C8, C9 A)

    private CanvasCard? CardOf(string key) => Canvas is { } l && l.IndexOf(key) is >= 0 and var i ? l.Cards[i] : null;

    /// <summary>C8 A: a double click or Enter. A file opens as in the 檔案總管; a note in 文件筆記; a folder folds or opens.</summary>
    public async Task ActivateCanvas(string key)
    {
        if (CardOf(key) is not { } card) return;
        if (card.Missing)
        {
            await Say("projects.canvas.gone");
            return;
        }
        switch (card.Kind)
        {
            case "file" when card.Path is { } path:
                if (ExplorerLister.ItemAt(path) is { } file) await Files.Open(file);
                else await Say("projects.canvas.gone");
                break;
            case "note" when card.Note is { } note:
                if (Content?.Notes.FirstOrDefault(n => n.Id.Value == note) is { } info)
                {
                    SetTab(2);
                    await OpenNoteAsync(info);
                }
                break;
            case "root" or "folder" or "notes" or "topics" or "topic":
                await FoldCanvas(key, card.Folded);
                break;
        }
    }

    /// <summary>Folds (<paramref name="open"/> false) or opens a card. C5 A: opening past 5,000 cards asks first.</summary>
    public async Task FoldCanvas(string key, bool open)
    {
        if (CardOf(key) is not { CanFold: true } card || _canvasChanges is null || Canvas is not { } l) return;
        if (open && card.Inside > 0 && l.Cards.Count + card.Inside > ProjectCanvas.MaxCards)
        {
            CanvasRoomAsk = key;
            Notify();
            return;
        }
        _canvasChanges.SetOpen(new Dictionary<string, bool> { [key] = open });
        ScheduleCanvasSave();
        await LoadCanvas();
    }

    /// <summary>C5 A: the answer to 要收起別的資料夾嗎？ Yes folds the deepest open folders (not the ones it is in) until there is
    /// room, and opens it, as one step.</summary>
    public async Task AnswerCanvasRoom(bool fold)
    {
        string? key = CanvasRoomAsk;
        CanvasRoomAsk = null;
        int at = key is not null && Canvas is { } layout ? layout.IndexOf(key) : -1;
        if (!fold || at < 0 || Canvas is not { } l || _canvasChanges is null)
        {
            await GoOnJumping(false);
            Notify();
            return;
        }
        var above = new HashSet<int>();
        for (int i = l.Cards[at].Parent; i >= 0; i = l.Cards[i].Parent) above.Add(i);
        int need = l.Cards.Count + l.Cards[at].Inside - ProjectCanvas.MaxCards;
        var open = new Dictionary<string, bool> { [key!] = true };
        var folded = new HashSet<int>();
        foreach (int i in Enumerable.Range(0, l.Cards.Count).Where(i => l.Cards[i] is { CanFold: true, Folded: false } && !above.Contains(i) && i != at)
                     .OrderByDescending(i => l.Cards[i].Depth).ThenByDescending(i => i))
        {
            if (need <= 0) break;
            if (folded.Any(f => l.Below(f).Contains(i))) continue;          // already gone with a folder it is in
            int removed = l.Below(i).Count - 1;
            if (removed <= 0) continue;
            open[l.Cards[i].Key] = false;
            folded.Add(i);
            need -= removed;
        }
        _canvasChanges.SetOpen(open);
        ScheduleCanvasSave();
        await LoadCanvas();
        await GoOnJumping(true);          // VW2a (D5 A): the search's jump waiting for this answer
    }

    /// <summary>C6 A: cards dragged (and what is under them).</summary>
    public void MoveCanvas(IReadOnlyList<string> keys, double dx, double dy)
    {
        if (_canvasChanges is null || Canvas is not { } l) return;
        _canvasChanges.Move(keys, dx, dy, grid: l.Grid);
        Canvas = ProjectCanvas.Arrange(l, _canvasChanges.Now);
        ScheduleCanvasSave();
        Notify();
    }

    /// <summary>重新排列 (the whole canvas, or one folder and what is under it).</summary>
    public void RearrangeCanvas(string? key = null)
    {
        if (_canvasChanges is null || Canvas is not { } l) return;
        var keys = key is null ? l.Cards.Select(c => c.Key).Concat(_canvasChanges.Now.Keys).ToList()
            : l.IndexOf(key) is >= 0 and var at ? l.Below(at).Select(i => l.Cards[i].Key).ToList() : [];
        _canvasChanges.Rearrange(keys, grid: l.Grid);
        Canvas = ProjectCanvas.Arrange(l, _canvasChanges.Now);
        ScheduleCanvasSave();
        Notify();
    }

    /// <summary>從畫布拿掉: a file that is gone goes off the canvas. No file is touched.</summary>
    public async Task RemoveFromCanvas(string key)
    {
        if (CardOf(key) is not { Missing: true } || _canvasChanges is null) return;
        _canvasChanges.Hide(key);
        ScheduleCanvasSave();
        await LoadCanvas();
        await Say("projects.canvas.done.removed");
    }

    /// <summary>隱藏連線 (kept with the canvas, not a step of 復原).</summary>
    public void SetCanvasLines(bool on)
    {
        if (_canvasChanges is null || _canvasChanges.View.Lines == on) return;
        _canvasChanges.View.Lines = on;
        _canvasChanges.Dirty = true;
        ScheduleCanvasSave();
        Notify();
    }

    /// <summary>Where the canvas is looked at (kept with it).</summary>
    public void KeepCanvasView(double zoom, double x, double y)
    {
        if (_canvasChanges is null) return;
        var v = _canvasChanges.View;
        if (Math.Abs(v.Zoom - zoom) < 1e-6 && Math.Abs(v.X - x) < 0.05 && Math.Abs(v.Y - y) < 0.05) return;
        v.Zoom = Math.Clamp(zoom, 0.001, 100);
        v.X = Math.Round(x, 1);
        v.Y = Math.Round(y, 1);
        _canvasChanges.Dirty = true;
        ScheduleCanvasSave();
    }

    /// <summary>C9 A: 在檔案總管中顯示: the 檔案 tab, with the file chosen.</summary>
    public async Task RevealFromCanvas(string key)
    {
        if (CardOf(key) is not { Path: { } path } card) return;
        SetTab(0);
        if (card.Kind == "root") await Files.GoSelect(path, path);
        else if (Path.GetDirectoryName(path.TrimEnd('\\')) is { } folder) await Files.GoSelect(folder, path);
    }

    /// <summary>C9 A: 在畫布中顯示 (from the 檔案總管): the 畫布 tab, with the card brought to the middle and ringed; the folders
    /// it is in are opened first (one step of 復原).</summary>
    public async Task<bool> ShowInCanvas(string fullPath)
    {
        if (Content is null) return false;
        if (Tab != CanvasTab) SetTab(CanvasTab);
        await LoadCanvas();
        return await JumpTo(fullPath);          // VW2a: shared with the search (D5 A), which also asks first past 5,000 cards
    }

    private async Task<bool> NotOnCanvas()
    {
        await Say("projects.canvas.not_found");
        return false;
    }

    // ------------------------------------------------------------------ saving

    private void ScheduleCanvasSave()
    {
        _canvasSaveTimer ??= new Timer(_ => Dispatcher.UIThread.Post(SaveCanvasNow), null, Timeout.Infinite, Timeout.Infinite);
        _canvasSaveTimer.Change(CanvasSaveDelay, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Saves the changes now (also when the tab is left or the project changes).</summary>
    public void SaveCanvasNow()
    {
        if (_canvasChanges is not { Dirty: true } changes || CanvasFile is not { } file) return;
        string title = Project?.Id.Value == _canvasOf && Project?.Name is { Length: > 0 } n ? n : "canvas";
        var doc = changes.Document(title.Length > 200 ? title[..200] : title);
        changes.Dirty = false;
        var before = _canvasSaved;
        _canvasSaved = Task.Run(async () =>
        {
            await before.ConfigureAwait(false);
            await CanvasSaving.WaitAsync().ConfigureAwait(false);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                CanvasArchive.Save(doc, file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    changes.Dirty = true;
                    SetMessage(string.Format(CultureInfo.CurrentCulture, T("projects.canvas.error.save"), e.Message));
                    Notify();
                });
            }
            finally { CanvasSaving.Release(); }
        });
    }

    /// <summary>Another project: what was drawn goes, the changes are saved, the folders are not watched.</summary>
    private void ClearCanvas()
    {
        SaveCanvasNow();
        _canvasBuild?.Cancel();
        _canvasBuild = null;
        CloseCanvasWatch();
        Canvas = null;
        CanvasBuilding = false;
        CanvasSorting = false;
        CanvasRoomAsk = null;
        CanvasFlash = null;
        ForgetCanvasFinds();
        _canvasOf = Guid.Empty;
        _canvasChanges = null;
    }

    /// <summary>The tab left: the changes are saved and the folders are not watched any more.</summary>
    private void LeaveCanvasTab()
    {
        SaveCanvasNow();
        CloseCanvasWatch();
        CanvasRoomAsk = null;
    }

    private void DisposeCanvas()
    {
        SaveCanvasNow();
        try { _canvasSaved.Wait(TimeSpan.FromSeconds(1)); } catch (AggregateException) { }          // the last change, before the program ends
        CloseCanvasWatch();
        if (_canvasHooked && CanvasWatchers is { } w) w.Changed -= OnCanvasFolders;
        _canvasSaveTimer?.Dispose();
        _canvasWatchTimer?.Dispose();
    }

    /// <summary>A card's short line (C4 A): a folder's count, a file's size and date, 找不到.</summary>
    public string CanvasMeta(CanvasCard card)
    {
        if (card.Missing) return T("projects.canvas.missing");
        if (card.Kind is "project" or "note") return "";
        if (card.CanFold) return string.Format(CultureInfo.CurrentCulture, T("projects.canvas.items"), card.Inside);
        string size = card.Size < 0 ? "" : card.Size < 1024 ? card.Size.ToString(CultureInfo.CurrentCulture) + " B"
            : card.Size < 1024 * 1024 ? (card.Size / 1024.0).ToString("0.#", CultureInfo.CurrentCulture) + " KB"
            : (card.Size / 1024.0 / 1024.0).ToString("0.#", CultureInfo.CurrentCulture) + " MB";
        return card.Modified == default ? size : size + "　" + card.Modified.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}
