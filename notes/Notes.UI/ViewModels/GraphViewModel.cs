using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Links;

namespace DuplexScanPDF.Notes.UI.ViewModels;

/// <summary>What the graph surface draws: nodes, their positions (in layout units) and links between them.
/// <see cref="SetId"/> changes when the set of notes changes (the surface then fits the picture to the screen);
/// positions arriving while the layout settles keep the same SetId.</summary>
public sealed class GraphScene
{
    public required int SetId { get; init; }
    public required GraphSceneNode[] Nodes { get; init; }
    public required double[] X { get; init; }
    public required double[] Y { get; init; }
    public required (int From, int To)[] Edges { get; init; }
    public bool Final { get; init; }
}

public sealed record GraphSceneNode(Guid Id, string Title, int Degree);

/// <summary>S6.83j J6: the card shown when the pointer rests on a note.</summary>
public sealed record GraphHoverInfo(string Title, string Folder, GraphCategoryInfo? Category, string Modified, string Links);

public sealed record GraphFolderOption(string? Root, string Label)
{
    public override string ToString() => Label;
}

/// <summary>NC N4 "關係圖" (PLAN 3.4): all notes, or only the notes near one note (1 or 2 links away); filters by
/// folder, recording, orphans. More than <see cref="MaxNodes"/> notes (NC-D7: 2,000) → only the area around one
/// note, with the reason. Building the graph and the layout run on background threads; the UI thread only swaps
/// finished positions in (GUI pause &lt; 1.5 s). Read only.</summary>
public sealed class GraphViewModel : NotesViewModelBase, IDisposable
{
    private readonly AllNotesViewModel _owner;
    private readonly Dictionary<Guid, NoteIndexEntry> _entries;
    private readonly CancellationTokenSource _life = new();
    private CancellationTokenSource _layout = new();
    private LinkGraph? _graph;
    private GraphScene? _scene;
    private Guid? _center, _selected;
    private bool _isLocal, _recordingOnly, _orphansOnly, _busy = true;
    private int _depth = 1;
    private static int s_setId;          // S6.83j: unique over every graph, so going back to a graph keeps its camera
    private readonly string _colorsPath;
    private GraphColorSettings _colors;
    private GraphPalette _palette = GraphPalette.Empty;
    private Guid? _returnedFrom;
    private GraphFolderOption _folder;
    private string _status = "", _limit = "", _count = "";
    private string? _statusKey, _limitKey, _countKey;
    private object?[] _statusArgs = [], _limitArgs = [], _countArgs = [];

    public GraphViewModel(AllNotesViewModel owner, IEnumerable<NoteIndexEntry> entries, IEnumerable<string> roots, Guid? center = null,
                          int maxNodes = LinkGraph.DefaultMaxDocuments)
    {
        _owner = owner;
        MaxNodes = maxNodes;
        _entries = [];
        foreach (var e in entries) if (e.IsLinkedNote) _entries.TryAdd(e.DocumentId, e);
        Folders = [new GraphFolderOption(null, Tx("graph.folder.all")), .. roots.Select(r => new GraphFolderOption(r, Path.GetFileName(r.TrimEnd('\\')) is { Length: > 0 } n ? n : r))];
        _folder = Folders[0];
        _center = center;
        _selected = center;
        _isLocal = center is not null;
        _colorsPath = owner.GraphColorsPath;
        _colors = GraphColorSettings.Load(_colorsPath);
        RebuildPalette();
        SetStatus("graph.status.organizing");
        BackCommand = new RelayCommand(() => _owner.CloseGraph());
        ShowAllCommand = new RelayCommand(() => { IsLocal = false; });
        ShowLocalCommand = new RelayCommand(p =>
        {
            if (p is string s && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int d)) _depth = Math.Clamp(d, 1, 2);
            if (_selected is { } sel) _center = sel;
            if (_center is null) return;
            _isLocal = true;
            RaiseMode();
            Recompute();
        }, _ => _selected is not null || _center is not null);
        OpenSelectedCommand = new RelayCommand(() => { if (SelectedEntry is { } e) _owner.OpenEntryFromGraph(e); }, () => SelectedEntry is not null);
        _ = BuildAsync();
    }

    public int MaxNodes { get; }
    public IReadOnlyList<GraphFolderOption> Folders { get; private set; }
    public RelayCommand BackCommand { get; }
    public RelayCommand ShowAllCommand { get; }
    public RelayCommand ShowLocalCommand { get; }
    public RelayCommand OpenSelectedCommand { get; }
    public ObservableCollection<LinkItem> SelectedBacklinks { get; } = [];

    /// <summary>Raised on the UI thread when the layout of the current set of notes is finished.</summary>
    public event Action? LayoutFinished;

    public GraphScene? Scene { get => _scene; private set => Set(ref _scene, value); }
    public bool IsBusy { get => _busy; private set => Set(ref _busy, value); }
    public string StatusText { get => _statusKey is null ? _status : Tx(_statusKey, _statusArgs); private set { _statusKey = null; if (Set(ref _status, value)) Raise(nameof(HasStatus)); } }
    private void SetStatus(string key, params object?[] args) { _statusKey = key; _statusArgs = args; _status = Tx(key, args); Raise(nameof(StatusText)); Raise(nameof(HasStatus)); }
    public bool HasStatus => _status.Length > 0;
    public string LimitText { get => _limitKey is null ? _limit : Tx(_limitKey, _limitArgs); private set { _limitKey = null; if (Set(ref _limit, value)) Raise(nameof(HasLimit)); } }
    private void SetLimit(string key, params object?[] args) { _limitKey = key; _limitArgs = args; _limit = Tx(key, args); Raise(nameof(LimitText)); Raise(nameof(HasLimit)); }
    public bool HasLimit => _limit.Length > 0;
    public string CountText { get => _countKey is null ? _count : Tx(_countKey, _countArgs); private set => Set(ref _count, value); }
    private void SetCount(string key, params object?[] args) { _countKey = key; _countArgs = args; _count = Tx(key, args); Raise(nameof(CountText)); }
    public int TotalNotes => _graph?.Nodes.Count ?? _entries.Count;

    public bool IsLocal
    {
        get => _isLocal;
        set
        {
            if (value && _center is null && _selected is null) return;
            if (value && _selected is { } s) _center = s;
            if (Set(ref _isLocal, value)) { RaiseMode(); Recompute(); }
        }
    }
    public int Depth => _depth;
    public bool IsAllMode => !_isLocal;
    public bool IsDepth1 => _isLocal && _depth == 1;
    public bool IsDepth2 => _isLocal && _depth == 2;
    private void RaiseMode() { Raise(nameof(IsLocal)); Raise(nameof(IsAllMode)); Raise(nameof(IsDepth1)); Raise(nameof(IsDepth2)); Raise(nameof(Depth)); }

    public GraphFolderOption Folder { get => _folder; set { if (value is not null && Set(ref _folder, value)) Recompute(); } }
    public bool RecordingOnly { get => _recordingOnly; set { if (Set(ref _recordingOnly, value)) Recompute(); } }
    public bool OrphansOnly { get => _orphansOnly; set { if (Set(ref _orphansOnly, value)) Recompute(); } }

    public Guid? SelectedId => _selected;
    public NoteIndexEntry? SelectedEntry => _selected is { } id && _entries.TryGetValue(id, out var e) ? e : null;
    public bool HasSelection => SelectedEntry is not null;
    public string SelectedTitle => SelectedEntry?.Title ?? "";
    public string SelectedInfo
    {
        get
        {
            if (_graph is null || _selected is not { } id) return "";
            int back = _graph.Backlinks(id).Count, outgoing = _graph.Outgoing(id).Count;
            return Tx("graph.info.selected", back, outgoing);
        }
    }
    public string BacklinksHeading => Tx(SelectedBacklinks.Count == 0 ? "graph.backlinks.empty" : "graph.backlinks.heading");

    /// <summary>Click on a node (or null to clear).</summary>
    public void Select(Guid? id)
    {
        if (id is { } g && !_entries.ContainsKey(g)) id = null;
        _selected = id;
        SelectedBacklinks.Clear();
        if (_graph is not null && id is { } sel)
            foreach (var b in _graph.Backlinks(sel))
                SelectedBacklinks.Add(new LinkItem(b.Source.Title, b.Context, _entries.GetValueOrDefault(b.Source.Id)));
        Raise(nameof(SelectedId)); Raise(nameof(SelectedEntry)); Raise(nameof(HasSelection)); Raise(nameof(SelectedTitle));
        Raise(nameof(SelectedInfo)); Raise(nameof(BacklinksHeading));
        OpenSelectedCommand.NotifyCanExecuteChanged();
        ShowLocalCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Double click on a node: open that note.</summary>
    public void Activate(Guid id)
    {
        if (_entries.TryGetValue(id, out var e)) _owner.OpenEntryFromGraph(e);
    }

    // ------------------------------------------------------------ S6.83j J1-J5: colour groups
    public GraphPalette Palette { get => _palette; private set { if (Set(ref _palette, value)) Raise(nameof(HiddenText)); } }

    private void RebuildPalette() => Palette = GraphCategories.Build(_entries.Values, _colors, k => Tx(k));

    /// <summary>J4 A: a group's colour (#RRGGBB), or null for its default. False when the text is not a colour.</summary>
    public bool SetColor(string key, string? hex)
    {
        if (hex is null) _colors.Colors.Remove(key);
        else if (GraphCategories.ParseColor(hex) is { } c) _colors.Colors[key] = GraphCategories.Hex(c);
        else return false;
        SaveColors();
        return true;
    }

    /// <summary>J5 A: hide or show a group (kept for the next time).</summary>
    public void SetHidden(string key, bool hidden)
    {
        _colors.Hidden.RemoveAll(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
        if (hidden) _colors.Hidden.Add(key);
        SaveColors();
    }

    private void SaveColors()
    {
        try { _colors.Save(_colorsPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { DuplexScanPDF.Dsp.Diagnostics.Record(ex); }
        RebuildPalette();
        _owner.PaintCards();          // S6.83l (K9 A): the cards follow
    }

    public string HiddenText => Palette.HiddenCount == 0 ? "" : Tx("graph.legend.hidden", Palette.HiddenCount);

    /// <summary>The group of a note (its colour and shape), or null.</summary>
    public GraphCategoryInfo? CategoryOf(Guid id) => Palette.Of.TryGetValue(id, out int c) ? Palette.Items[c] : null;

    /// <summary>J6 A: what the card under the pointer says.</summary>
    public GraphHoverInfo? HoverInfo(Guid id)
    {
        if (!_entries.TryGetValue(id, out var e)) return null;
        int back = _graph?.Backlinks(id).Count ?? 0, outgoing = _graph?.Outgoing(id).Count ?? 0;
        string modified = e.ModifiedUtc is { } m ? Tx("graph.card.modified", m.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)) : "";
        var cat = CategoryOf(id);
        return new GraphHoverInfo(e.Title, cat?.Label ?? "", cat, modified, Tx("graph.info.selected", back, outgoing));
    }

    /// <summary>J9: the note the user came back from (the surface flashes it once).</summary>
    public Guid? ReturnedFrom { get => _returnedFrom; set => Set(ref _returnedFrom, value); }

    // ------------------------------------------------------------ S6.83j J8: the right-click menu
    public bool CanOpenInNewWindow => _owner.OpenInNewWindow is not null;

    public void OpenInNewWindow(Guid id)
    {
        if (_entries.TryGetValue(id, out var e)) _owner.OpenInNewWindow?.Invoke(e);
    }

    /// <summary>"只看附近 1／2 層" around <paramref name="id"/>.</summary>
    public void ShowNear(Guid id, int depth)
    {
        if (!_entries.ContainsKey(id)) return;
        Select(id);
        ShowLocalCommand.Execute(depth.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>The same graph (mode, depth, filters) over a new index (after a rename or a new link).</summary>
    internal GraphViewModel Rebuilt(IEnumerable<NoteIndexEntry> entries, IEnumerable<string> roots)
    {
        var vm = new GraphViewModel(_owner, entries, roots, _isLocal ? _center : null, MaxNodes) { Language = Language };
        vm._depth = _depth;
        vm._recordingOnly = _recordingOnly;
        vm._orphansOnly = _orphansOnly;
        vm._folder = vm.Folders.FirstOrDefault(f => string.Equals(f.Root, _folder.Root, StringComparison.OrdinalIgnoreCase)) ?? vm.Folders[0];
        return vm;
    }

    /// <summary>The [[ list for "加連結到…": up to 8 notes whose title has <paramref name="query"/> (not <paramref name="source"/>).</summary>
    public IReadOnlyList<NoteIndexEntry> LinkCandidates(Guid source, string query)
    {
        string q = query.Trim();
        return _entries.Values.Where(e => e.DocumentId != source && (q.Length == 0 || e.Title.Contains(q, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(e => q.Length > 0 && e.Title.StartsWith(q, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(e => e.Title, StringComparer.CurrentCulture)
            .Take(8).ToList();
    }

    /// <summary>The text "加連結到…" adds at the end of the source note: [[title]] (with the short id when the title is shared).</summary>
    public string? LinkText(Guid target)
    {
        if (!_entries.TryGetValue(target, out var t)) return null;
        bool shared = _entries.Values.Count(e => string.Equals(Links.WikiLinks.NormalizeTitle(e.Title), Links.WikiLinks.NormalizeTitle(t.Title), StringComparison.OrdinalIgnoreCase)) > 1;
        return Links.WikiLinks.Format(t.Title, null, shared ? t.DocumentId : null);
    }

    public string EditMessage { get => _editMessage; private set => Set(ref _editMessage, value); }
    private string _editMessage = "";

    /// <summary>J8 A 改名: the notes' own rename (the [[links]] in other notes follow). Returns the new graph, or null with <see cref="EditMessage"/>.</summary>
    public async Task<GraphViewModel?> RenameAsync(Guid id, string newTitle)
    {
        if (!_entries.TryGetValue(id, out var entry)) return null;
        if (entry.IsMarkdownNote) { EditMessage = Tx("graph.edit.md_later"); return null; }          // LN1: .md edits come with the editor (LN2)
        var r = await Task.Run(() => GraphNoteEdits.Rename(_owner.Env, _owner.Entries, entry, newTitle));
        return await AfterEdit(r);
    }

    /// <summary>J8 A 加連結到…: adds a line [[target]] at the end of the source note and saves it.</summary>
    public async Task<GraphViewModel?> AddLinkAsync(Guid source, Guid target)
    {
        if (!_entries.TryGetValue(source, out var entry) || LinkText(target) is not { } link) return null;
        if (entry.IsMarkdownNote) { EditMessage = Tx("graph.edit.md_later"); return null; }
        var r = await Task.Run(() => GraphNoteEdits.AppendLine(_owner.Env, entry, link));
        return await AfterEdit(r);
    }

    private async Task<GraphViewModel?> AfterEdit((bool Ok, string Key, object?[] Args) r)
    {
        EditMessage = Tx(r.Key, r.Args);
        if (!r.Ok) return null;
        var vm = await _owner.ReopenGraphAfterEditAsync(this);
        if (vm is not null) vm.EditMessage = EditMessage;
        return vm;
    }

    // ------------------------------------------------------------ building
    private async Task BuildAsync()
    {
        try
        {
            var entries = _entries.Values.ToList();
            _graph = await Task.Run(() => LinkGraph.Build(entries, int.MaxValue), _life.Token);
            Raise(nameof(TotalNotes));
            if (_selected is not null) Select(_selected);
            Recompute();
        }
        catch (OperationCanceledException) { }
        catch (InvalidDataException ex) { IsBusy = false; SetStatus("graph.status.failed", ErrorLabel(ex, "error.read")); }
    }

    /// <summary>Which notes to draw, from the mode and filters. Fast (sets only); the layout runs afterwards.</summary>
    private void Recompute()
    {
        if (_graph is not { } g) return;
        var allowed = new HashSet<Guid>();
        foreach (var n in g.Nodes)
        {
            var e = _entries[n.Id];
            if (_folder.Root is { } root && !string.Equals(e.Root, root, StringComparison.OrdinalIgnoreCase)) continue;
            if (_recordingOnly && !e.HasRecording) continue;
            allowed.Add(n.Id);
        }
        if (_orphansOnly) allowed.IntersectWith(g.Orphans().Select(o => o.Id));
        string limit = "";
        HashSet<Guid> chosen;
        if (_isLocal && _center is { } c)
        {
            chosen = Local(g, c, _depth, allowed);
        }
        else if (allowed.Count <= MaxNodes)
        {
            chosen = allowed;
        }
        else
        {
            // NC-D7: too many for the whole picture → the area around the selected (or most linked) note
            var degree = Degrees(g);
            Guid center = _selected is { } s && allowed.Contains(s) ? s
                : allowed.OrderByDescending(id => degree.GetValueOrDefault(id)).ThenBy(id => id).First();
            int depth = 2;
            chosen = Local(g, center, depth, allowed);
            if (chosen.Count > MaxNodes) { depth = 1; chosen = Local(g, center, depth, allowed); }
            if (chosen.Count > MaxNodes)
                chosen = [.. chosen.OrderBy(id => id == center ? 0 : 1).ThenByDescending(id => degree.GetValueOrDefault(id)).ThenBy(id => id).Take(MaxNodes)];
            string title = _entries[center].Title;
            SetLimit("graph.limit", allowed.Count, MaxNodes, title, depth, chosen.Count);
            limit = LimitText;
        }
        if (limit.Length == 0) LimitText = "";
        var nodes = g.Nodes.Where(n => chosen.Contains(n.Id)).ToList();
        var edges = g.Edges.Where(e => chosen.Contains(e.From) && chosen.Contains(e.To)).ToList();
        if (nodes.Count == g.Nodes.Count) SetCount("graph.count.all", nodes.Count, edges.Count);
        else SetCount("graph.count.filtered", nodes.Count, g.Nodes.Count, edges.Count);
        StartLayout(nodes, edges);
    }

    private static HashSet<Guid> Local(LinkGraph g, Guid center, int depth, HashSet<Guid> allowed)
    {
        var (nodes, _) = g.Neighborhood(center, depth);
        var set = nodes.Select(n => n.Id).Where(id => allowed.Contains(id) || id == center).ToHashSet();
        return set;
    }

    private static Dictionary<Guid, int> Degrees(LinkGraph g)
    {
        var d = new Dictionary<Guid, int>();
        foreach (var e in g.Edges) { d[e.From] = d.GetValueOrDefault(e.From) + 1; d[e.To] = d.GetValueOrDefault(e.To) + 1; }
        return d;
    }

    private void StartLayout(List<GraphNode> nodes, List<GraphEdge> edges)
    {
        _layout.Cancel();
        _layout = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
        var token = _layout.Token;
        int setId = Interlocked.Increment(ref s_setId);
        IsBusy = true;
        if (nodes.Count == 0) StatusText = ""; else SetStatus("graph.status.layout", nodes.Count);
        if (nodes.Count == 0)
        {
            Scene = new GraphScene { SetId = setId, Nodes = [], X = [], Y = [], Edges = [], Final = true };
            IsBusy = false;
            SetStatus(_orphansOnly ? "graph.empty.orphans" : "graph.empty.filtered");
            LayoutFinished?.Invoke();
            return;
        }
        _ = Task.Run(() =>
        {
            var layout = new GraphLayout(nodes.Select(n => n.Id), edges.Select(e => (e.From, e.To)));
            var byId = nodes.ToDictionary(n => n.Id);
            var index = new Dictionary<Guid, int>();
            for (int i = 0; i < layout.Nodes.Count; i++) index[layout.Nodes[i]] = i;
            var degree = new int[layout.Nodes.Count];
            var pairs = new List<(int, int)>(edges.Count);
            var seen = new HashSet<(int, int)>();
            foreach (var e in edges)
            {
                int a = index[e.From], b = index[e.To];
                if (!seen.Add(a < b ? (a, b) : (b, a))) continue;   // A→B and B→A: one line
                degree[a]++; degree[b]++;
                pairs.Add((a, b));
            }
            var sceneNodes = layout.Nodes.Select((id, i) => new GraphSceneNode(id, byId[id].Title, degree[i])).ToArray();
            var edgeArray = pairs.ToArray();
            layout.Run(token, p =>
            {
                var scene = new GraphScene { SetId = setId, Nodes = sceneNodes, X = p.X, Y = p.Y, Edges = edgeArray, Final = p.Final };
                Dispatcher.UIThread.Post(() =>
                {
                    if (token.IsCancellationRequested) return;
                    Scene = scene;
                    if (!scene.Final) return;
                    IsBusy = false;
                    StatusText = "";
                    LayoutFinished?.Invoke();
                });
            });
        }, token).ContinueWith(_ => { }, TaskScheduler.Default);
    }

    public void Dispose()
    {
        _life.Cancel();
        _layout.Cancel();
    }

    protected override void OnLanguageChanged()
    {
        Folders = [new GraphFolderOption(null, Tx("graph.folder.all")), .. Folders.Skip(1)];
        if (_folder.Root is null) _folder = Folders[0];
        RebuildPalette();          // "(top level)" / "other" in the new language
        Raise(nameof(HiddenText));
    }
}
