using Avalonia.Threading;

namespace DuplexScanPDF.Shell.UI.Search;

/// <summary>S6.30 (G1-G4 A): the state of the 搜尋全部 panel. The words and what was found stay until the program closes;
/// they are never written to disk. Used on the UI thread.</summary>
public sealed class SearchViewModel(GlobalSearch search, Action<FoundItem> open) : IDisposable
{
    public const int FirstRows = 5, MoreRows = 20, RecentRows = 20;
    private static readonly FoundList Waiting = new([], false);
    private readonly Dictionary<FoundGroup, int> _shown = [];
    private CancellationTokenSource _run = new();
    private int _recentRead;
    private bool _disposed;

    /// <summary>How long after the last key the search starts (tests make it shorter).</summary>
    public TimeSpan Delay { get; set; } = TimeSpan.FromMilliseconds(300);
    public GlobalSearch Search { get; } = search;
    /// <summary>S6.63 (D5 A): the commands with these words. Asked on the UI thread: it depends on the page.</summary>
    public Func<string, IReadOnlyList<FoundItem>>? Commands { get; set; }
    public bool IsOpen { get; private set; }
    public string Query { get; private set; } = "";
    /// <summary>Nothing typed: 最近 is shown.</summary>
    public bool ShowsRecent => GlobalSearch.Terms(Query).Count == 0;
    /// <summary>Null until it was read.</summary>
    public IReadOnlyList<FoundItem>? Recent { get; private set; }
    public IReadOnlyDictionary<FoundGroup, FoundList> Found { get; private set; } = new Dictionary<FoundGroup, FoundList>();
    public bool Done => ShowsRecent || Found.Count > 0 && Found.Values.All(f => f.Done);
    /// <summary>S6.33: how far the files themselves are read, as last told.</summary>
    public ContentProgress? Reading { get; private set; }
    /// <summary>The chosen one among <see cref="Choices"/>.</summary>
    public int Selected { get; private set; }

    public event Action? Changed;

    public IEnumerable<FoundItem> Shown(FoundGroup group) => Found.TryGetValue(group, out var f) ? f.Items.Take(_shown.GetValueOrDefault(group, FirstRows)) : [];
    public bool HasMore(FoundGroup group) => Found.TryGetValue(group, out var f) && f.Items.Count > _shown.GetValueOrDefault(group, FirstRows);

    /// <summary>Everything that can be opened now, from the top down.</summary>
    public IReadOnlyList<FoundItem> Choices => ShowsRecent ? Recent ?? [] : Enum.GetValues<FoundGroup>().SelectMany(Shown).ToList();

    public void Open()
    {
        IsOpen = true;
        Selected = 0;
        _ = ReadRecent();
        // what was found may have changed since
        if (!ShowsRecent) Start(TimeSpan.Zero);
        Changed?.Invoke();
    }

    public void Close()
    {
        if (!IsOpen) return;
        IsOpen = false;
        _run.Cancel();
        Changed?.Invoke();
    }

    public void SetQuery(string? text)
    {
        if ((text ?? "") == Query) return;
        Query = text ?? "";
        _shown.Clear();
        Reading = null;
        Selected = 0;
        Found = new Dictionary<FoundGroup, FoundList>();
        Start(Delay);
        Changed?.Invoke();
    }

    public void More(FoundGroup group)
    {
        _shown[group] = _shown.GetValueOrDefault(group, FirstRows) + MoreRows;
        Changed?.Invoke();
    }

    public void Move(int step)
    {
        int count = Choices.Count;
        if (count == 0) return;
        Selected = Math.Clamp(Selected + step, 0, count - 1);
        Changed?.Invoke();
    }

    public void Choose(FoundItem? item)
    {
        if (item is null) return;
        Close();
        open(item);
    }

    public void ChooseSelected() => Choose(Choices.ElementAtOrDefault(Selected));

    /// <summary>VW2a (D5 A): Ctrl+Enter on a file in a project: 在畫布中顯示. It answers whether it took the item (null: not offered,
    /// 實驗功能 off).</summary>
    public Func<FoundItem, bool>? InCanvas { get; set; }

    /// <summary>VW2a (D5 A): Ctrl+Enter: the chosen file on its project's 畫布 (nothing happens for what is not a project's file).</summary>
    public void ChooseSelectedInCanvas()
    {
        if (Choices.ElementAtOrDefault(Selected) is not { } item || InCanvas is not { } inCanvas) return;
        Close();
        if (!inCanvas(item)) Open();
    }

    private async void Start(TimeSpan delay)
    {
        _run.Cancel();
        var run = _run = new CancellationTokenSource();
        if (ShowsRecent || _disposed) return;
        string query = Query;
        try { await Task.Delay(delay, run.Token); }
        catch (OperationCanceledException) { return; }
        // the same words again: what is shown stays until the new lists come
        if (Found.Count == 0) Found = Enum.GetValues<FoundGroup>().ToDictionary(g => g, _ => Waiting);
        bool again = Found.Any(f => f.Key != FoundGroup.Commands && f.Value.Items.Count > 0);
        Found = new Dictionary<FoundGroup, FoundList>(Found) { [FoundGroup.Commands] = new FoundList(Commands?.Invoke(query) ?? [], true) };
        Changed?.Invoke();
        await Search.Run(query, (group, list) => Dispatcher.UIThread.Post(() =>
        {
            if (run.IsCancellationRequested || again && !list.Done && list.Reading is null) return;
            if (list.Reading is not null) Reading = list.Reading;
            // only the count of the files read went on: the list stays as it is
            if (Found.TryGetValue(group, out var old) && old is { Done: false, Reading: not null } && list is { Done: false, Reading: not null }
                && old.Failed == list.Failed && old.Partial == list.Partial && old.Items.SequenceEqual(list.Items))
            {
                Changed?.Invoke();
                return;
            }
            var chosen = Choices.ElementAtOrDefault(Selected);
            Found = new Dictionary<FoundGroup, FoundList>(Found) { [group] = list };
            // a group above filled: the one the person moved to stays the chosen one
            if (Selected > 0 && chosen is not null && Choices.ToList().IndexOf(chosen) is >= 0 and var at) Selected = at;
            Selected = Math.Clamp(Selected, 0, Math.Max(0, Choices.Count - 1));
            Changed?.Invoke();
        }), run.Token);
    }

    private async Task ReadRecent()
    {
        int read = ++_recentRead;
        IReadOnlyList<FoundItem> now;
        try { now = await Task.Run(() => Search.Recent(RecentRows)); }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException or IOException) { now = []; }
        if (read != _recentRead || _disposed) return;
        Recent = now;
        if (ShowsRecent) Selected = Math.Clamp(Selected, 0, Math.Max(0, now.Count - 1));
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _disposed = true;
        _run.Cancel();
    }
}
