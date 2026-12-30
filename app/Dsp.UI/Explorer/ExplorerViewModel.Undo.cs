using System.Globalization;
using Avalonia.Threading;

namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>One item of a change that 復原 can turn back: <see cref="From"/> where it was (null: it was made),
/// <see cref="Made"/> where it is now, and how it looked right after the change.</summary>
public sealed record ExplorerUndoItem(string? From, string Made, bool Folder, DateTime WriteUtc, long Length, int Files);

/// <summary>The last change of the 檔案總管 (S6.83f, F5 A): "rename", "move", "copy", "new", "moved_other" (moved to
/// another drive: the original is in the 資源回收筒), "delete" (to the 資源回收筒) or "forever" (cannot come back).</summary>
public sealed record ExplorerUndo(string Kind, IReadOnlyList<ExplorerUndoItem> Items);

public sealed partial class ExplorerViewModel
{
    /// <summary>The change 復原 (Ctrl+Z) turns back next (null: none). VW0a (W6 A): from the program's one list of
    /// <see cref="ExplorerHistory.Steps"/> changes, shared by every window.</summary>
    public ExplorerUndo? LastChange => Changes.History.Last;

    /// <summary>Another window (or the 專案畫布) changed the list: the menus follow. Maybe off the UI thread.</summary>
    private void OnHistoryChanged()
    {
        if (_disposed) return;
        if (Dispatcher.UIThread.CheckAccess()) Notify();
        else Dispatcher.UIThread.Post(() => { if (!_disposed) Notify(); });
    }

    public bool CanUndo => LastChange is not null;

    /// <summary>The words of the menu's 復原 line: 復原 改名 and so on.</summary>
    public string UndoText => LastChange is { } u ? string.Format(CultureInfo.CurrentCulture, T("explorer.undo.what"), T("explorer.undo.kind." + u.Kind)) : T("explorer.act.undo");

    /// <summary>Remembers a change that worked. Call off the UI thread: a folder is counted.</summary>
    private static ExplorerUndoItem? Look(string? from, string made)
    {
        try
        {
            if (Directory.Exists(made))
            {
                var (bytes, files, folders) = ExplorerLister.FolderSize(made);
                return new ExplorerUndoItem(from, made, true, Directory.GetLastWriteTimeUtc(made), bytes, files + folders);
            }
            if (File.Exists(made))
            {
                var info = new FileInfo(made);
                return new ExplorerUndoItem(from, made, false, info.LastWriteTimeUtc, info.Length, 1);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private async Task Remember(string kind, IEnumerable<(string? From, string Made)> done)
    {
        var history = Changes.History;
        history.ClearAgain();          // S6.83g: a new change: what was undone is not done again
        var list = done.ToList();
        if (kind is "delete" or "forever" or "moved_other")
        {
            if (list.Count > 0) history.Add(new ExplorerUndo(kind, []));
            return;
        }
        var items = await Task.Run(() => list.Select(d => Look(d.From, d.Made)).OfType<ExplorerUndoItem>().ToList());
        if (items.Count > 0) history.Add(new ExplorerUndo(kind, items));
    }

    /// <summary>Whether the item is still as the change left it (another program may have changed it since).</summary>
    private static bool AsLeft(ExplorerUndoItem item) => Look(null, item.Made) is { } now
        && now.Folder == item.Folder && now.Length == item.Length && now.Files == item.Files && (item.Folder || now.WriteUtc == item.WriteUtc);

    /// <summary>復原 (F5 A): 改名 and 搬移 go back, what was made or copied goes to the 資源回收筒. Nothing that was changed
    /// after it; what went to the 資源回收筒 comes back from there by hand; 永久刪除 cannot come back. VW0a (W6 A): again and
    /// again, newest first, up to <see cref="ExplorerHistory.Steps"/> changes.</summary>
    public async Task Undo()
    {
        if (Changes.History.TakeLast() is not { } u)
        {
            Say(T("explorer.undo.nothing"), error: true);
            return;
        }
        switch (u.Kind)
        {
            case "delete":
            case "moved_other":
                Say(T("explorer.undo.recycled"), error: true);
                Notify();
                return;
            case "forever":
                Say(T("explorer.undo.forever"), error: true);
                Notify();
                return;
        }
        var back = await Reverse(u, "explorer.done.undone");
        // S6.83g (G4 A): what was undone can be done again; what went to the 資源回收筒 comes back from there by hand
        if ((u.Kind is "copy" or "new" ? new ExplorerUndo("recycled", []) : back) is { } again) Changes.History.AddAgain(again);
        Notify();
    }

    /// <summary>S6.83g (G4 A): the change 取消復原 (Ctrl+Y) does again next (null: none). VW0a: every 復原 since the last new change.</summary>
    public ExplorerUndo? NextChange => Changes.History.Next;

    public bool CanRedo => NextChange is not null;

    /// <summary>取消復原 (Ctrl+Y, G4 A): 改名 and 搬移 that 復原 turned back are done again, as 復原 does: not what was changed since.</summary>
    public async Task Redo()
    {
        if (Changes.History.TakeNext() is not { } n)
        {
            Say(T("explorer.redo.nothing"), error: true);
            return;
        }
        if (n.Kind == "recycled")
        {
            Say(T("explorer.redo.recycled"), error: true);
            Notify();
            return;
        }
        if (await Reverse(n, "explorer.done.redone") is { } back) Changes.History.AddBack(back);
        Notify();
    }

    /// <summary>Turns <paramref name="u"/> back; the change that would turn it back again (null: nothing was turned back).</summary>
    private async Task<ExplorerUndo?> Reverse(ExplorerUndo u, string doneKey)
    {
        CancelQuestions();
        var again = new List<ExplorerUndoItem>();
        var (results, changed) = await Change(ops =>
        {
            ops.Restoring = true;          // VW0a (W8 A): the project's record says restore
            var done = new List<ExplorerOpResult>();
            int skipped = 0;
            foreach (var item in u.Items)
            {
                if (!AsLeft(item) || ExplorerLister.ItemAt(item.Made) is not { } now)
                {
                    skipped++;
                    continue;
                }
                if (u.Kind is "copy" or "new")
                {
                    done.AddRange(ops.Delete([now]));
                    continue;
                }
                string from = item.From!, name = Path.GetFileName(from);
                string? back = Path.GetDirectoryName(from);
                if (back is null) continue;
                ExplorerOpResult result;
                if (string.Equals(Path.GetDirectoryName(item.Made), back, StringComparison.OrdinalIgnoreCase))
                    result = ops.Rename(now, name);
                else
                {
                    result = ops.Move([now], back, ExplorerConflict.Ask)[0];
                    if (result.Ok && result.Target is { } t && !string.Equals(Path.GetFileName(t), name, StringComparison.Ordinal) && ExplorerLister.ItemAt(t) is { } there)
                        result = ops.Rename(there, name) with { Source = item.Made };
                    else if (result.Outcome == "exists") result = result with { Outcome = "failed", Code = ExplorerCodes.FileExists };
                }
                done.Add(result);
                if (result.Ok && Look(item.Made, from) is { } turned) again.Add(turned);          // where it was is where it goes again
            }
            return (done, skipped);
        });
        Report(results, doneKey);
        if (changed > 0)
            Say((results.Any(r => r.Ok) ? Message + " " : "") + string.Format(CultureInfo.CurrentCulture, T("explorer.undo.changed"), changed), error: true);
        await Refresh();
        return again.Count > 0 ? new ExplorerUndo(u.Kind, again) : null;
    }
}
