namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>VW0a (W6 A): the file changes 復原 (Ctrl+Z) and 取消復原 (Ctrl+Y) go through, one list for the whole program:
/// every 檔案總管 window and, from VW1, the 專案畫布. At most <see cref="Steps"/> changes; the oldest one is dropped.
/// A new change empties what 取消復原 would do again. Use on the UI thread; <see cref="Changed"/> tells every window.</summary>
public sealed class ExplorerHistory
{
    public const int Steps = 20;

    private readonly List<ExplorerUndo> _back = [], _again = [];
    private readonly object _gate = new();

    /// <summary>Raised after either list changed (on the thread that changed it).</summary>
    public event Action? Changed;

    /// <summary>The change 復原 turns back next (null: none).</summary>
    public ExplorerUndo? Last { get { lock (_gate) return _back.Count > 0 ? _back[^1] : null; } }

    /// <summary>The change 取消復原 does again next (null: none).</summary>
    public ExplorerUndo? Next { get { lock (_gate) return _again.Count > 0 ? _again[^1] : null; } }

    public int Count { get { lock (_gate) return _back.Count; } }
    public int AgainCount { get { lock (_gate) return _again.Count; } }

    /// <summary>A new change: remembered; what was undone is not done again.</summary>
    public void Add(ExplorerUndo change)
    {
        lock (_gate)
        {
            _again.Clear();
            Push(_back, change);
        }
        Changed?.Invoke();
    }

    /// <summary>A new change that cannot be remembered (nothing worked): what was undone is still not done again.</summary>
    public void ClearAgain()
    {
        lock (_gate)
        {
            if (_again.Count == 0) return;
            _again.Clear();
        }
        Changed?.Invoke();
    }

    /// <summary>Takes the change 復原 turns back (null: none).</summary>
    public ExplorerUndo? TakeLast() => Take(_back);

    /// <summary>Takes the change 取消復原 does again (null: none).</summary>
    public ExplorerUndo? TakeNext() => Take(_again);

    /// <summary>What 復原 turned back: 取消復原 can do it again.</summary>
    public void AddAgain(ExplorerUndo change)
    {
        lock (_gate) Push(_again, change);
        Changed?.Invoke();
    }

    /// <summary>What 取消復原 did again: 復原 can turn it back again (what else could be done again stays).</summary>
    public void AddBack(ExplorerUndo change)
    {
        lock (_gate) Push(_back, change);
        Changed?.Invoke();
    }

    private ExplorerUndo? Take(List<ExplorerUndo> list)
    {
        ExplorerUndo? taken;
        lock (_gate)
        {
            if (list.Count == 0) return null;
            taken = list[^1];
            list.RemoveAt(list.Count - 1);
        }
        Changed?.Invoke();
        return taken;
    }

    private static void Push(List<ExplorerUndo> list, ExplorerUndo change)
    {
        list.Add(change);
        if (list.Count > Steps) list.RemoveRange(0, list.Count - Steps);
    }
}
