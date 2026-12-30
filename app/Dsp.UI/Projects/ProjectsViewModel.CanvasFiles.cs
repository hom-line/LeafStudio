extern alias leafcore;

using System.Globalization;
using DuplexScanPDF.Notes.Canvas;
using DuplexScanPDF.Shell.UI.Explorer;
using FileIdentity = leafcore::Leaf.Workspace.FileIdentity;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>VW2b (spec _handoff/VW2_CANVAS_CARDS_SPEC_zh_TW.md, D9-D14 A, V21-V25 A): files changed on the 畫布, and the
/// topics and references.
/// <para>Files are changed through the 檔案 tab's 檔案總管 (<see cref="ExplorerViewModel.CanvasNew"/>…): the same checks, the
/// same records (made "canvas") and the same 復原 list, so a change made here can be turned back in the 檔案總管 too.</para>
/// <para>D12 A: Ctrl+Z on the canvas turns back the last thing done on it, a layout step or a file change. Each file change
/// is kept with how many layout steps were done when it was made (<see cref="CanvasChanges.Steps"/>); while the 檔案總管's
/// newest change is still that one, it comes first. When the 檔案總管 changed something since, its changes are its own.</para>
/// <para>D13 A: topics only point at cards (dashed lines); D14 A: references are files outside the project, kept in the canvas
/// file, only looked at; a changed original is marked (● 原件已更新), a moved one found again by its NTFS number.</para></summary>
public sealed partial class ProjectsViewModel
{
    private readonly record struct FileStep(long Depth, ExplorerUndo Step, long Made);

    private readonly List<FileStep> _canvasFileBack = [], _canvasFileAgain = [];

    /// <summary>What was just done on the canvas, for the line under it (null: nothing new); with 復原 when it can be turned back.</summary>
    public (string Text, bool Undo, bool Error)? CanvasToast { get; private set; }
    /// <summary>The file or topic whose name is typed on its card now (D10, D11 A): its path, or a topic's key.</summary>
    public string? CanvasRenaming { get; private set; }
    /// <summary>H4 A, as in the 檔案總管: the rename that waits for 「改了副檔名…」.</summary>
    public (string Key, string Name)? CanvasAskingExtension { get; private set; }
    /// <summary>V25 A: Delete asked (the cards' keys, the project's files and folders).</summary>
    public IReadOnlyList<string>? CanvasAskingDelete { get; private set; }
    /// <summary>D13 A: 刪掉主題 asked (its ID).</summary>
    public string? CanvasAskingTopic { get; private set; }
    /// <summary>D9 A: files from outside dropped on a folder: 複製到這裡／引用（不複製）／取消.</summary>
    public (IReadOnlyList<string> Paths, string Target)? CanvasAskingDrop { get; private set; }

    public (string Text, bool Undo, bool Error)? TakeCanvasToast()
    {
        var t = CanvasToast;
        CanvasToast = null;
        return t;
    }

    private void Toast(string text, bool undo = false, bool error = false)
    {
        CanvasToast = text.Length == 0 ? null : (text, undo, error);
        Notify();
    }

    /// <summary>The key of the card whose name is being typed (null: none, or not drawn yet).</summary>
    public string? CanvasRenamingKey => CanvasRenaming is not { } r || Canvas is not { } l ? null
        : r.StartsWith("topic:", StringComparison.Ordinal) ? (l.IndexOf(r) >= 0 ? r : null)
        : l.Cards.FirstOrDefault(c => c.Path is { } p && !c.Ref && string.Equals(p, r, StringComparison.OrdinalIgnoreCase))?.Key;

    /// <summary>F2 or 重新命名: the card's name can be typed (false: it cannot be renamed; why is said).</summary>
    public bool StartCanvasRename(string key)
    {
        if (CardOf(key) is not { } card) return false;
        if (CanvasWhyNot(key) is { } why)
        {
            Toast(why, error: true);
            return false;
        }
        CanvasRenaming = card.Kind == "topic" ? card.Key : card.Path;
        Notify();
        return true;
    }

    /// <summary>D10 A: a folder card that can take something new (the small dot, 新建 ▸).</summary>
    public bool CanvasCanTakeNew(string key) => FolderOf(key) is { } folder && Files.CanvasWhyNot(folder) is null;

    public void StopCanvasRename()
    {
        if (CanvasRenaming is null) return;
        CanvasRenaming = null;
        Notify();
    }

    // ------------------------------------------------------------------ what may be done

    /// <summary>Why a card cannot be renamed, moved or deleted on the canvas (null: it can). A reference, a note, a group: only
    /// looked at (D14 A).</summary>
    public string? CanvasWhyNot(string key)
    {
        if (CardOf(key) is not { } card) return T("projects.canvas.gone");
        if (card.Kind == "topic") return card.Key == "inbox" ? T("projects.canvas.topic.inbox_fixed") : null;
        if (card.Ref) return T("projects.canvas.ref.only_look");
        if (!card.IsProjectItem || card.Kind == "root") return T("projects.canvas.not_here");
        return Files.CanvasWhyNotItem(card.Path!);
    }

    /// <summary>D9, D11 A: the words beside a card under a drag (null: it takes nothing; it is not lit). <paramref name="outside"/>:
    /// files from outside the project, which are copied (or referenced); else the project's cards, which are moved.</summary>
    public string? CanvasDropText(string target, bool outside, IReadOnlyCollection<string>? dragged = null)
    {
        if (CardOf(target) is not { } card || card.Missing || card.Ref) return null;
        if (card.Kind == "topic")
            return string.Format(CultureInfo.CurrentCulture, T("projects.canvas.drop.topic"), card.Name);
        if (card.Kind is not ("root" or "folder") || card.Path is not { } folder) return null;
        if (dragged is not null && dragged.Contains(target)) return null;
        if (dragged is not null && dragged.Select(CardOf).Any(c => c is { Path: { } p } && (string.Equals(p, folder, StringComparison.OrdinalIgnoreCase) || ExplorerPaths.Within(folder, p))))
            return null;          // not into itself
        if (dragged is not null && !dragged.Select(CardOf).Any(c => c is { IsProjectItem: true, Kind: not "root" })) return null;
        if (Files.CanvasWhyNot(folder) is not null) return null;
        return string.Format(CultureInfo.CurrentCulture, T(outside ? "projects.canvas.drop.copy" : "projects.canvas.drop.move"), card.Name);
    }

    // ------------------------------------------------------------------ D10 A: 新建 ▸

    private string? FolderOf(string key) => CardOf(key) is { Kind: "root" or "folder", Ref: false, Missing: false, Path: { } p } ? p : null;

    /// <summary>新建 ▸ 資料夾 (kind "folder") or one of the 檔案總管's kinds, in the folder card <paramref name="parent"/>: its name can
    /// be typed at once. A folded folder opens first (its own step of 復原).</summary>
    public async Task NewOnCanvas(string parent, string kind) => await NewOnCanvas(parent, f => f.CanvasNew(FolderOf(parent)!, kind));

    /// <summary>新建 ▸ one of Windows' 新增 kinds.</summary>
    public async Task NewShellOnCanvas(string parent, ShellNewKind kind) => await NewOnCanvas(parent, f => f.CanvasNewShell(FolderOf(parent)!, kind));

    private async Task NewOnCanvas(string parent, Func<ExplorerViewModel, Task<ExplorerCanvasResult>> make)
    {
        if (FolderOf(parent) is null || _canvasChanges is null) return;
        if (CardOf(parent) is { Folded: true }) _canvasChanges.SetOpen(new Dictionary<string, bool> { [parent] = true });
        var r = await make(Files);
        await AfterFiles(r);
        if (r.Ok && r.Made.Count > 0)
        {
            CanvasRenaming = r.Made[0];
            Notify();
        }
    }

    // ------------------------------------------------------------------ D11 A: 改名, 搬移

    /// <summary>F2 done: the new name (a topic's too). Changing a 副檔名 asks first (H4 A).</summary>
    public async Task RenameOnCanvas(string key, string name)
    {
        CanvasRenaming = null;
        name = name.Trim();
        if (CardOf(key) is not { } card || name.Length == 0 || name == card.Name)
        {
            Notify();
            return;
        }
        if (card.TopicId is { } topic)
        {
            if (_canvasChanges?.EditTopic(topic, name: name) == true) await CanvasStepDone();
            else Notify();
            return;
        }
        if (CanvasWhyNot(key) is { } why)
        {
            Toast(why, error: true);
            return;
        }
        if (ExplorerViewModel.CanvasChangesExtension(card.Path!, name) && CanvasAskingExtension?.Key != key + "|ok")
        {
            CanvasAskingExtension = (key, name);
            Notify();
            return;
        }
        CanvasAskingExtension = null;
        await AfterFiles(await Files.CanvasRename(card.Path!, name));
    }

    public async Task AnswerCanvasExtension(bool yes)
    {
        if (CanvasAskingExtension is not { } ask) return;
        CanvasAskingExtension = null;
        if (!yes)
        {
            Notify();
            return;
        }
        CanvasAskingExtension = (ask.Key + "|ok", ask.Name);
        try { await RenameOnCanvas(ask.Key, ask.Name); }
        finally { CanvasAskingExtension = null; }
    }

    /// <summary>Cards dropped on a card (D11 A): on a folder, the project's files and folders among them are moved there (the
    /// others stay); on a topic, they are put in it (D13 A).</summary>
    public async Task DropCardsOn(IReadOnlyList<string> keys, string target)
    {
        if (CardOf(target) is not { } on || _canvasChanges is null) return;
        if (on.TopicId is { } topic)
        {
            int n = _canvasChanges.AddToTopic(topic, keys);
            if (n > 0)
            {
                await CanvasStepDone();
                Toast(string.Format(CultureInfo.CurrentCulture, T("projects.canvas.topic.added"), n, on.Name), undo: true);
            }
            return;
        }
        if (FolderOf(target) is not { } folder) return;
        var paths = keys.Select(CardOf).Where(c => c is { IsProjectItem: true, Kind: not "root" }).Select(c => c!.Path!).ToList();
        if (paths.Count == 0) return;
        var r = await Files.CanvasMove(paths, folder);
        await AfterFiles(r, r.Ok ? string.Format(CultureInfo.CurrentCulture, T("projects.canvas.done.moved"), on.Name) : null);
    }

    // ------------------------------------------------------------------ V25 A: Delete

    /// <summary>Delete on the chosen cards: references, topic cards and lines to topics only leave the canvas (a topic asks once);
    /// the project's files and folders go to the 資源回收筒 after one question.</summary>
    public async Task DeleteOnCanvas(IReadOnlyList<string> keys)
    {
        if (_canvasChanges is null) return;
        var cards = keys.Select(CardOf).OfType<CanvasCard>().ToList();
        var refs = cards.Where(c => c.RefId is not null).ToList();
        foreach (var r in refs) _canvasChanges.RemoveRef(r.RefId!);
        if (refs.Count > 0)
        {
            await CanvasStepDone();
            Toast(string.Format(CultureInfo.CurrentCulture, T("projects.canvas.ref.removed"), refs.Count), undo: true);
        }
        if (cards.FirstOrDefault(c => c is { Kind: "topic" } && c.Key != "inbox") is { } topic)
        {
            CanvasAskingTopic = topic.TopicId;
            Notify();
            return;
        }
        var files = cards.Where(c => c is { IsProjectItem: true, Kind: not "root" }).Select(c => c.Key).ToList();
        if (files.Count == 0) return;
        if (files.Select(CanvasWhyNot).FirstOrDefault(w => w is not null) is { } why)
        {
            Toast(why, error: true);
            return;
        }
        CanvasAskingDelete = files;
        Notify();
    }

    public async Task AnswerCanvasDelete(bool yes)
    {
        if (CanvasAskingDelete is not { } keys) return;
        CanvasAskingDelete = null;
        if (!yes)
        {
            Notify();
            return;
        }
        var paths = keys.Select(CardOf).Where(c => c?.Path is not null).Select(c => c!.Path!).ToList();
        await AfterFiles(await Files.CanvasDelete(paths));
    }

    /// <summary>Shift+Delete (V25 A): 永久刪除 asks twice, as in the 檔案總管, so it is asked there: the 檔案 tab opens with the
    /// file chosen and the first question up.</summary>
    public async Task ForeverFromCanvas(string key)
    {
        if (CardOf(key) is not { IsProjectItem: true, Kind: not "root", Path: { } path }) return;
        if (CanvasWhyNot(key) is { } why)
        {
            Toast(why, error: true);
            return;
        }
        SetTab(0);
        if (Path.GetDirectoryName(path.TrimEnd('\\')) is { } folder) await Files.GoSelect(folder, path);
        if (Files.Selected.Count == 1 && string.Equals(Files.Selected[0].FullPath, path, StringComparison.OrdinalIgnoreCase)) Files.AskForever();
    }

    // ------------------------------------------------------------------ D9 A: dragged in

    /// <summary>Files dragged onto the canvas (<paramref name="fromLeaf"/>: from Leaf's 檔案總管). The project's files: on empty
    /// room the camera goes to the card; on a folder they are moved there; on a topic, put in it. Others: on a folder, asked
    /// (複製／引用); on empty room, referenced in the 收集箱; on a topic, referenced and put in it.</summary>
    public async Task DropOnCanvas(IReadOnlyList<string> paths, string? target)
    {
        if (Content is not { } content || _canvasChanges is null || paths.Count == 0) return;
        var roots = content.Roots.Select(r => r.Path).ToList();
        bool Inside(string p) => roots.Any(r => string.Equals(p.TrimEnd('\\'), r.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) || ExplorerPaths.Within(p, r));
        var mine = paths.Where(Inside).ToList();
        var others = paths.Where(p => !Inside(p)).ToList();
        var on = target is null ? null : CardOf(target);
        if (mine.Count > 0)
        {
            if (on is null || on.Missing || on.Ref) await JumpTo(mine[0]);
            else if (on.TopicId is not null) await DropCardsOn(mine.Select(KeyOfPath).OfType<string>().ToList(), target!);
            else if (FolderOf(target!) is { } folder)
            {
                var r = await Files.CanvasMove(mine, folder);
                await AfterFiles(r, r.Ok ? string.Format(CultureInfo.CurrentCulture, T("projects.canvas.done.moved"), on.Name) : null);
            }
        }
        if (others.Count == 0) return;
        if (on is { Kind: "root" or "folder", Ref: false, Missing: false })
        {
            CanvasAskingDrop = (others, target!);
            Notify();
        }
        else
        {
            var added = await AddCanvasRefs(others, null);
            if (on?.TopicId is { } topic && added.Count > 0 && _canvasChanges.AddToTopic(topic, added.Select(a => a.Key)) > 0) await CanvasStepDone();
        }
    }

    /// <summary>The answer to 複製到這裡／引用（不複製）／取消.</summary>
    public async Task AnswerCanvasDrop(string answer)
    {
        if (CanvasAskingDrop is not { } ask) return;
        CanvasAskingDrop = null;
        if (answer == "copy" && FolderOf(ask.Target) is { } folder) await AfterFiles(await Files.CanvasCopyIn(ask.Paths, folder));
        else if (answer == "ref") await AddCanvasRefs(ask.Paths, ask.Target);
        else Notify();
    }

    /// <summary>Whether a path is in one of the project's folders (a drag of the project's own files).</summary>
    public bool CanvasHolds(string path) => Content is { } c
        && c.Roots.Any(r => string.Equals(path.TrimEnd('\\'), r.Path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) || ExplorerPaths.Within(path, r.Path));

    private string? KeyOfPath(string path) => Canvas?.Cards.FirstOrDefault(c => !c.Ref && c.Path is { } p && string.Equals(p, path, StringComparison.OrdinalIgnoreCase))?.Key
        ?? (_canvasAssets.TryGetValue(ProjectCanvas.NormalPath(path), out var id) ? ProjectCanvas.AssetKey(id) : ProjectCanvas.PathKey(path));

    // ------------------------------------------------------------------ D14 A: references

    /// <summary>引用 files or folders outside the project (新建 ▸ 引用別處的…, or dragged in): kept in the canvas file, under the
    /// card <paramref name="under"/> (null: the 收集箱). What was added.</summary>
    public async Task<IReadOnlyList<CanvasReference>> AddCanvasRefs(IReadOnlyList<string> paths, string? under)
    {
        if (_canvasChanges is null || Content is not { } content) return [];
        var roots = content.Roots.Select(r => r.Path).ToList();
        var (made, refused) = await Task.Run(() =>
        {
            var list = new List<CanvasReference>();
            int no = 0;
            foreach (string raw in paths)
            {
                string p;
                try { p = Path.GetFullPath(raw).TrimEnd('\\'); }
                catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { no++; continue; }
                if (p.Length < 3) p += "\\";          // a whole drive
                if (p.StartsWith(@"\\", StringComparison.Ordinal) || p.Length > 1000 || roots.Any(r => string.Equals(p, r.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) || ExplorerPaths.Within(p, r)))
                {
                    no++;          // a network path (\\server\…) is not kept, nor one of the project's own (that is a card already)
                    continue;
                }
                bool folder = Directory.Exists(p);
                if (!folder && !File.Exists(p)) { no++; continue; }
                long size = -1;
                DateTimeOffset? modified = null;
                try
                {
                    if (!folder)
                    {
                        var info = new FileInfo(p);
                        size = info.Length;
                        modified = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                var id = Network(p) ? null : FileIdentity.Of(p);
                list.Add(new CanvasReference(Guid.NewGuid().ToString("N"), p, folder, size, modified, id?.Volume, id?.Index, under));
            }
            return (list, no);
        });
        var added = _canvasChanges.AddRefs(made);
        if (added.Count > 0)
        {
            await CanvasStepDone();
            Toast(string.Format(CultureInfo.CurrentCulture, T("projects.canvas.ref.added"), added.Count), undo: true);
        }
        if (refused > 0 || added.Count < made.Count)
            Toast((added.Count > 0 ? string.Format(CultureInfo.CurrentCulture, T("projects.canvas.ref.added"), added.Count) + " " : "")
                + string.Format(CultureInfo.CurrentCulture, T("projects.canvas.ref.refused"), refused + made.Count - added.Count), undo: added.Count > 0, error: true);
        return added;
    }

    private static bool Network(string path)
    {
        try { return Path.GetPathRoot(path) is { Length: > 0 } root && new DriveInfo(root).DriveType == DriveType.Network; }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>● 原件已更新 › 知道了: the original's new size and time are kept (not a step of 復原).</summary>
    public async Task KnowCanvasRef(string key)
    {
        if (CardOf(key) is not { RefId: { } id } || _canvasChanges?.Ref(id) is not { } r) return;
        var now = await Task.Run(() =>
        {
            try
            {
                var info = new FileInfo(r.Path);
                return info.Exists ? r with { Size = info.Length, Modified = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero) } : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        });
        if (now is null) return;
        _canvasChanges.UpdateRef(now, step: false);
        ScheduleCanvasSave();
        await LoadCanvas();
    }

    /// <summary>重新指定… on a grey reference card: where the original is now (the Windows file dialog's answer).</summary>
    public async Task RepointCanvasRef(string key, string path)
    {
        if (CardOf(key) is not { RefId: { } id } || _canvasChanges?.Ref(id) is not { } r) return;
        bool folder = Directory.Exists(path);
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || folder != r.Folder || !folder && !File.Exists(path))
        {
            Toast(T("projects.canvas.ref.repoint_bad"), error: true);
            return;
        }
        var now = await Task.Run(() => Look(r with { Path = Path.GetFullPath(path).TrimEnd('\\') }));
        _canvasChanges.UpdateRef(now, step: true);
        await CanvasStepDone();
        Toast(string.Format(CultureInfo.CurrentCulture, T("projects.canvas.ref.repointed"), Path.GetFileName(now.Path)), undo: true);
    }

    private static CanvasReference Look(CanvasReference r)
    {
        try
        {
            long size = -1;
            DateTimeOffset? modified = null;
            if (!r.Folder)
            {
                var info = new FileInfo(r.Path);
                size = info.Length;
                modified = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);
            }
            var id = Network(r.Path) ? null : FileIdentity.Of(r.Path);
            return r with { Size = size, Modified = modified, Volume = id?.Volume ?? r.Volume, Index = id?.Index ?? r.Index };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return r; }
    }

    /// <summary>Before the canvas is worked out: references whose original is gone are looked for by their NTFS number on the
    /// same drive (not on a network drive); found, the card follows (one step of 復原) and it is said.</summary>
    private async Task FindMovedRefs()
    {
        if (_canvasChanges is not { Refs.Count: > 0 } changes) return;
        var refs = changes.Refs.ToList();
        var found = await Task.Run(() =>
        {
            var list = new List<CanvasReference>();
            foreach (var r in refs)
            {
                if (r.Volume is null || r.Index is null || (r.Folder ? Directory.Exists(r.Path) : File.Exists(r.Path)) || Network(r.Path)) continue;
                if (FileIdentity.Find(r.Path, new FileIdentity.Id(r.Volume, r.Index)) is { } now && !string.Equals(now, r.Path, StringComparison.OrdinalIgnoreCase)
                    && now.Length <= 1000)
                    list.Add(r with { Path = now.TrimEnd('\\') });
            }
            return list;
        });
        if (found.Count == 0 || !ReferenceEquals(changes, _canvasChanges)) return;
        foreach (var r in found) changes.UpdateRef(r, step: true);
        ScheduleCanvasSave();
        Toast(string.Format(CultureInfo.CurrentCulture, T("projects.canvas.ref.followed"), Path.GetFileName(found[0].Path), found.Count), undo: true);
    }

    /// <summary>How many references' originals changed since they were last looked at (the line at the top).</summary>
    public int CanvasStaleRefs => Canvas?.Cards.Count(c => c.Stale) ?? 0;

    /// <summary>Leaf's window came back to the front: references are looked at again (D14 A).</summary>
    public async Task CanvasWindowBack()
    {
        if (Tab == CanvasTab && _canvasChanges is { Refs.Count: > 0 } && Canvas is not null) await LoadCanvas();
    }

    // ------------------------------------------------------------------ D13 A: topics

    public IReadOnlyList<CanvasTopic> CanvasTopics => _canvasChanges?.Topics ?? [];

    /// <summary>新主題: its name can be typed at once.</summary>
    public async Task NewCanvasTopic()
    {
        if (_canvasChanges?.AddTopic(T("projects.canvas.topic.new_name")) is not { } id) return;
        await CanvasStepDone();
        CanvasRenaming = "topic:" + id;
        Notify();
    }

    public async Task ColorCanvasTopic(string key, string? color)
    {
        if (CardOf(key)?.TopicId is not { } id) return;
        if (_canvasChanges?.EditTopic(id, color: color, clearColor: color is null) == true) await CanvasStepDone();
    }

    public async Task AnswerCanvasTopic(bool yes)
    {
        if (CanvasAskingTopic is not { } id) return;
        CanvasAskingTopic = null;
        string name = _canvasChanges?.Topic(id)?.Name ?? "";
        if (yes && _canvasChanges?.RemoveTopic(id) == true)
        {
            await CanvasStepDone();
            Toast(string.Format(CultureInfo.CurrentCulture, T("projects.canvas.topic.removed"), name), undo: true);
        }
        else Notify();
    }

    /// <summary>加到主題 ▸ (the chosen cards).</summary>
    public async Task AddToCanvasTopic(string topicId, IReadOnlyList<string> keys)
    {
        if (_canvasChanges is null) return;
        int n = _canvasChanges.AddToTopic(topicId, keys);
        if (n == 0) return;
        await CanvasStepDone();
        Toast(string.Format(CultureInfo.CurrentCulture, T("projects.canvas.topic.added"), n, TopicName(topicId)), undo: true);
    }

    /// <summary>從主題拿掉 (the file is not touched).</summary>
    public async Task RemoveFromCanvasTopic(string topicId, string key)
    {
        if (_canvasChanges?.RemoveFromTopic(topicId, key) == true) await CanvasStepDone();
    }

    public string TopicName(string id) => id == CanvasArchive.InboxId ? T("projects.canvas.inbox") : _canvasChanges?.Topic(id)?.Name ?? "";

    /// <summary>停在卡片上 (D13 A): 「也在：依據與參考、參考資料」 (empty: in no topic).</summary>
    public string CanvasAlsoIn(string key)
    {
        if (_canvasChanges is null) return "";
        var names = _canvasChanges.TopicsOf(key).Select(t => TopicName(t.Id)).ToList();
        return names.Count == 0 ? "" : string.Format(CultureInfo.CurrentCulture, T("projects.canvas.topic.also_in"), string.Join("、", names));
    }

    private void ForgetCanvasQuestions()
    {
        CanvasToast = null;
        CanvasRenaming = null;
        CanvasAskingExtension = null;
        CanvasAskingDelete = null;
        CanvasAskingTopic = null;
        CanvasAskingDrop = null;
    }

    // ------------------------------------------------------------------ after a change

    /// <summary>A layout, topic or reference step was made.</summary>
    private async Task CanvasStepDone()
    {
        ScheduleCanvasSave();
        await LoadCanvas();
    }

    /// <summary>A file change was made (or refused): it is said, it is kept for Ctrl+Z (D12 A), what was changed about the cards
    /// follows them (cards without an ID are named by their paths), and the canvas is worked out again.</summary>
    private async Task AfterFiles(ExplorerCanvasResult r, string? said = null)
    {
        if (_canvasChanges is not { } c) return;
        if (r.Step is { } step)
        {
            _canvasFileBack.Add(new FileStep(c.Steps, step, c.Made));
            _canvasFileAgain.Clear();
            c.ClearRedo();
            Follow(step);
        }
        if (CanvasFileIds is { } ids) await ids.Idle;
        await LoadCanvas();
        bool undo = r.Step is { Kind: not ("delete" or "moved_other") };
        if (r.Message.Length > 0 || said is not null) Toast(said is not null && r.Ok ? said : r.Message, undo: r.Ok && undo, error: !r.Ok);
    }

    private void Follow(ExplorerUndo step)
    {
        var moves = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var i in step.Items)
            if (i.From is { } from) moves[ProjectCanvas.PathKey(from)] = ProjectCanvas.PathKey(i.Made);
        if (moves.Count > 0) _canvasChanges!.Rename(moves);
    }

    /// <summary>Ctrl+Z (D12 A): the last thing done on the canvas, a layout step or a file change; Ctrl+Y does it again.</summary>
    public async Task UndoCanvas(bool redo = false)
    {
        if (_canvasChanges is not { } c) return;
        var list = redo ? _canvasFileAgain : _canvasFileBack;
        if (list.Count > 0)
        {
            var top = list[^1];
            bool current = redo ? top.Made == c.Made && ReferenceEquals(Files.Changes.History.Next, top.Step)
                : ReferenceEquals(Files.Changes.History.Last, top.Step);
            if (!current) list.Clear();          // the 檔案總管 changed or turned back something since: its changes are its own now
            else if (top.Depth == c.Steps)
            {
                list.RemoveAt(list.Count - 1);
                var history = Files.Changes.History;
                var before = redo ? history.Last : history.Next;
                string said = await Files.CanvasUndo(redo);
                var after = redo ? history.Last : history.Next;
                if (after is not null && !ReferenceEquals(after, before))
                {
                    (redo ? _canvasFileBack : _canvasFileAgain).Add(new FileStep(top.Depth, after, c.Made));
                    Follow(after);
                }
                ScheduleCanvasSave();
                if (CanvasFileIds is { } ids) await ids.Idle;
                await LoadCanvas();
                if (said.Length > 0) Toast(said, error: Files.MessageIsError);
                return;
            }
        }
        if (!(redo ? c.Redo() : c.Undo())) return;
        ScheduleCanvasSave();
        await LoadCanvas();
    }
}
