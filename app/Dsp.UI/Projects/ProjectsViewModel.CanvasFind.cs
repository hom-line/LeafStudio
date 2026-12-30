using System.Globalization;
using System.Text;
using Avalonia.Media;
using Avalonia.Threading;
using DuplexScanPDF.Shell.UI.Explorer;
using DuplexScanPDF.Shell.UI.Preview;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>One thing the 畫布's search found (D5 A): a file or folder (<see cref="Path"/>) or a project note (<see cref="Note"/>).</summary>
public sealed record CanvasHit(string Name, string? Path, Guid? Note);

/// <summary>Spec _handoff/VW2_CANVAS_CARDS_SPEC_zh_TW.md, VW2a (D2-D8 A): looking and finding on the 畫布. Nothing here changes a file.
/// <para>D2, D3 A: pictures and first lines for the cards on screen, asked for when the camera stops; D4 A: 導圖 or 縮略圖 and its
/// order, kept with the canvas; D5 A: the search (names, folded folders too); D6 A: the type filter (not kept); D7 A: the small
/// map on or off (kept).</para></summary>
public sealed partial class ProjectsViewModel
{
    /// <summary>D5 A: the search waits this long after the last key.</summary>
    public static readonly TimeSpan CanvasFindDelay = TimeSpan.FromMilliseconds(200);
    /// <summary>D5 A: at most this many found, and this many files and folders looked at.</summary>
    public const int CanvasMaxHits = 5000, CanvasMaxLooked = 200_000;
    /// <summary>D3 A: the pictures kept in memory, and asked for at once.</summary>
    public const int CanvasMaxPictures = 400, CanvasMaxAsking = 24;
    /// <summary>D3 A: a text card's first lines (read from the first 4 KB).</summary>
    public const int CanvasFirstBytes = 4096, CanvasFirstLineCount = 6;

    /// <summary>D3 A: files whose first lines are drawn on a big card.</summary>
    public static readonly IReadOnlySet<string> CanvasTextTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".log", ".csv", ".tsv", ".json", ".xml", ".yml", ".yaml", ".ini", ".toml", ".cfg", ".cs", ".py", ".js", ".ts",
        ".html", ".htm", ".css", ".sql", ".ps1", ".bat", ".cmd", ".sh", ".c", ".cpp", ".h", ".hpp", ".java", ".go", ".rs", ".kt", ".swift", ".rb", ".php", ".r", ".tex",
    };

    private static readonly EnumerationOptions FindListing = new()
    {
        IgnoreInaccessible = true, RecurseSubdirectories = false, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
    };

    private readonly Dictionary<string, IImage> _canvasPics = new(StringComparer.Ordinal);
    private readonly Queue<string> _canvasPicOrder = new();
    private readonly Dictionary<string, string> _canvasLines = new(StringComparer.Ordinal);
    private readonly HashSet<string> _canvasAsking = new(StringComparer.Ordinal), _canvasNone = new(StringComparer.Ordinal);
    private CancellationTokenSource? _canvasFind, _canvasPicsCancel;
    private HashSet<ExplorerFilter> _canvasFilter = [];
    private string? _canvasPendingJump;

    /// <summary>A picture or first lines are ready (the page draws again).</summary>
    public event Action? CanvasPictureReady;

    // ------------------------------------------------------------------ D4 A, D7 A

    /// <summary>縮略圖 (false: 導圖).</summary>
    public bool CanvasGrid => _canvasChanges?.View.Mode == "grid";
    /// <summary>縮略圖's order: null by name, "date", "kind".</summary>
    public string? CanvasSort => _canvasChanges?.View.Sort;
    /// <summary>D7 A: the small map is on.</summary>
    public bool CanvasMapOn => _canvasChanges?.View.Map != false;
    /// <summary>D4 A: big cards in a row of 縮略圖 (the page sets it from its width).</summary>
    public int CanvasColumns { get; private set; } = 6;

    private CanvasShape CanvasShapeNow => new(CanvasGrid, CanvasSort, CanvasColumns);

    private void Rearranged()
    {
        if (_canvasChanges is not null && Canvas is { } l) Canvas = ProjectCanvas.Arrange(l, _canvasChanges.Now, CanvasShapeNow);
    }

    /// <summary>D4 A: 導圖 (false) or 縮略圖 (true); kept with the canvas, not a step of 復原.</summary>
    public void SetCanvasGrid(bool grid)
    {
        if (_canvasChanges is null || CanvasGrid == grid) return;
        _canvasChanges.View.Mode = grid ? "grid" : null;
        _canvasChanges.Dirty = true;
        Rearranged();
        CanvasCameraReset = true;
        ScheduleCanvasSave();
        Notify();
    }

    /// <summary>The page should show the whole canvas again (the cards were placed another way); it takes it.</summary>
    public bool CanvasCameraReset { get; set; }

    /// <summary>D4 A: 縮略圖's order (null: by name, "date", "kind").</summary>
    public void SetCanvasSort(string? sort)
    {
        if (_canvasChanges is null || sort is not (null or "date" or "kind") || CanvasSort == sort) return;
        _canvasChanges.View.Sort = sort;
        _canvasChanges.Dirty = true;
        Rearranged();
        ScheduleCanvasSave();
        Notify();
    }

    /// <summary>D4 A: how many big cards fit in a row (from the page's width).</summary>
    public void SetCanvasColumns(int columns)
    {
        columns = Math.Clamp(columns, ProjectCanvas.MinColumns, ProjectCanvas.MaxColumns);
        if (columns == CanvasColumns) return;
        CanvasColumns = columns;
        if (!CanvasGrid) return;
        Rearranged();
        Notify();
    }

    /// <summary>D7 A: the small map on or off (kept with the canvas).</summary>
    public void SetCanvasMap(bool on)
    {
        if (_canvasChanges is null || CanvasMapOn == on) return;
        _canvasChanges.View.Map = on ? null : false;
        _canvasChanges.Dirty = true;
        ScheduleCanvasSave();
        Notify();
    }

    /// <summary>D2 A: 顯示成卡片 on or off for these cards (one step of 復原).</summary>
    public void SetCanvasCard(IReadOnlyCollection<string> keys, bool on)
    {
        if (_canvasChanges is null || Canvas is null) return;
        var files = keys.Where(k => CardOf(k) is { CanFold: false, Kind: not "project" }).ToList();
        if (files.Count == 0) return;
        _canvasChanges.SetCard(files, on);
        Rearranged();
        ScheduleCanvasSave();
        Notify();
    }

    /// <summary>D2 A: the card is drawn big (顯示成卡片).</summary>
    public bool CanvasIsCard(string key) => _canvasChanges?.Now.TryGetValue(key, out var o) == true && o.Card == true;

    // ------------------------------------------------------------------ D6 A: the type filter

    /// <summary>The types shown (empty: all). Not kept: a new canvas shows all.</summary>
    public IReadOnlySet<ExplorerFilter> CanvasFilter => _canvasFilter;

    public void SetCanvasFilter(IEnumerable<ExplorerFilter> filters)
    {
        var set = filters.Where(f => f != ExplorerFilter.All).ToHashSet();
        if (set.SetEquals(_canvasFilter)) return;
        _canvasFilter = set;
        Notify();
    }

    /// <summary>A card passes the filter: folders always (so that the tree does not break), files by their type.</summary>
    public bool CanvasPasses(CanvasCard card)
    {
        if (_canvasFilter.Count == 0 || card.Kind is not ("file" or "note")) return true;
        var kind = card.Kind == "note" ? ExplorerKind.Note : ExplorerKinds.OfExtension(Path.GetExtension(card.Name));
        return _canvasFilter.Any(f => f switch
        {
            ExplorerFilter.Pdf => kind == ExplorerKind.Pdf,
            ExplorerFilter.Image => kind == ExplorerKind.Image,
            ExplorerFilter.Audio => kind == ExplorerKind.Audio,
            ExplorerFilter.Office => kind == ExplorerKind.Office,
            ExplorerFilter.Note => kind == ExplorerKind.Note,
            _ => kind is ExplorerKind.Program or ExplorerKind.Other,
        });
    }

    // ------------------------------------------------------------------ D5 A: the search

    /// <summary>The words looked for (empty: no search).</summary>
    public string CanvasQuery { get; private set; } = "";
    /// <summary>What was found, in the tree's order.</summary>
    public IReadOnlyList<CanvasHit> CanvasHits { get; private set; } = [];
    /// <summary>The one gone to last (−1: none yet).</summary>
    public int CanvasHitAt { get; private set; } = -1;
    public bool CanvasFinding { get; private set; }
    /// <summary>The search box is open.</summary>
    public bool CanvasFindOpen { get; private set; }

    public void OpenCanvasFind()
    {
        CanvasFindOpen = true;
        Notify();
    }

    /// <summary>Esc: the search box closes and the canvas is as before.</summary>
    public void CloseCanvasFind()
    {
        _canvasFind?.Cancel();
        CanvasFindOpen = false;
        CanvasQuery = "";
        CanvasHits = [];
        CanvasHitAt = -1;
        CanvasFinding = false;
        Notify();
    }

    /// <summary>The words changed: looked for <see cref="CanvasFindDelay"/> after the last key, off the UI thread.</summary>
    public async Task FindInCanvas(string query)
    {
        _canvasFind?.Cancel();
        query = query.Trim();
        CanvasQuery = query;
        CanvasHitAt = -1;
        if (query.Length == 0 || Content is not { } c)
        {
            CanvasHits = [];
            CanvasFinding = false;
            Notify();
            return;
        }
        var cancel = new CancellationTokenSource();
        _canvasFind = cancel;
        CanvasFinding = true;
        Notify();
        try
        {
            await Task.Delay(CanvasFindDelay, cancel.Token);
            var roots = c.Roots.Select(r => r.Path).ToList();
            var notes = c.Notes.Select(n => (n.Id.Value, n.Title)).ToList();
            var hits = await Task.Run(() => Look(query, roots, notes, cancel.Token), cancel.Token);
            if (cancel.IsCancellationRequested) return;
            CanvasHits = hits;
        }
        catch (OperationCanceledException) { return; }
        finally
        {
            if (_canvasFind == cancel) CanvasFinding = false;
        }
        Notify();
    }

    /// <summary>D5 A: names (not the contents) in the project folders, folded folders too, then the project's notes.</summary>
    public static List<CanvasHit> Look(string query, IReadOnlyList<string> roots, IReadOnlyList<(Guid Id, string Title)> notes, CancellationToken cancel = default)
    {
        var hits = new List<CanvasHit>();
        int looked = 0;
        foreach (string root in roots)
        {
            var todo = new Stack<string>();
            todo.Push(root);
            while (todo.Count > 0 && hits.Count < CanvasMaxHits && looked < CanvasMaxLooked)
            {
                cancel.ThrowIfCancellationRequested();
                string folder = todo.Pop();
                List<FileSystemInfo> inside;
                try
                {
                    inside = new DirectoryInfo(folder).EnumerateFileSystemInfos("*", FindListing)
                        .OrderBy(i => (i.Attributes & FileAttributes.Directory) == 0).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { continue; }
                var sub = new List<string>();
                foreach (var info in inside)
                {
                    looked++;
                    bool dir = (info.Attributes & FileAttributes.Directory) != 0;
                    if (info.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)) hits.Add(new CanvasHit(info.Name, info.FullName, null));
                    if (dir && (info.Attributes & FileAttributes.ReparsePoint) == 0) sub.Add(info.FullName);
                    if (hits.Count >= CanvasMaxHits) break;
                }
                for (int k = sub.Count - 1; k >= 0; k--) todo.Push(sub[k]);
            }
        }
        foreach (var (id, title) in notes)
            if (hits.Count < CanvasMaxHits && title.Contains(query, StringComparison.CurrentCultureIgnoreCase)) hits.Add(new CanvasHit(title, null, id));
        return hits;
    }

    /// <summary>Which cards now drawn were found (null: no search, or nothing found: then nothing fades).</summary>
    public bool[]? CanvasLit()
    {
        if (Canvas is not { } l || CanvasQuery.Length == 0 || CanvasHits.Count == 0) return null;
        var paths = CanvasHits.Where(h => h.Path is not null).Select(h => ProjectCanvas.NormalPath(h.Path!)).ToHashSet(StringComparer.Ordinal);
        var notes = CanvasHits.Where(h => h.Note is not null).Select(h => h.Note!.Value).ToHashSet();
        var lit = new bool[l.Cards.Count];
        for (int i = 0; i < lit.Length; i++)
            lit[i] = l.Cards[i].Path is { } p ? paths.Contains(ProjectCanvas.NormalPath(p)) : l.Cards[i].Note is { } n && notes.Contains(n);
        return lit;
    }

    /// <summary>Which cards are faded: by the filter (D6 A), and, while searching, all but what was found and the folders it is in
    /// (D5 A). Null: none.</summary>
    public bool[]? CanvasFaded()
    {
        if (Canvas is not { } l) return null;
        var lit = CanvasLit();
        if (lit is null && _canvasFilter.Count == 0) return null;
        var keep = new bool[l.Cards.Count];
        if (lit is not null)
            for (int i = 0; i < lit.Length; i++)
                if (lit[i])
                {
                    keep[i] = true;
                    foreach (int a in l.Above(i)) keep[a] = true;
                }
        var faded = new bool[l.Cards.Count];
        for (int i = 0; i < faded.Length; i++)
            faded[i] = lit is not null && !keep[i] || !CanvasPasses(l.Cards[i]);
        return faded;
    }

    /// <summary>Enter (Shift+Enter: <paramref name="back"/>): the next thing found, brought to the middle and ringed; a folder it
    /// is in is opened first (C5 A: asked first when that would pass 5,000 cards).</summary>
    public async Task NextCanvasHit(bool back = false)
    {
        if (CanvasHits.Count == 0) return;
        CanvasHitAt = CanvasHitAt < 0 ? (back ? CanvasHits.Count - 1 : 0) : (CanvasHitAt + (back ? -1 : 1) + CanvasHits.Count) % CanvasHits.Count;
        var hit = CanvasHits[CanvasHitAt];
        if (hit.Note is { } note)
        {
            string key = ProjectCanvas.NoteKey(note);
            if (CardOf(key) is null && CardOf("notes") is { Folded: true })
            {
                _canvasChanges?.SetOpen(new Dictionary<string, bool> { ["notes"] = true });
                ScheduleCanvasSave();
                await LoadCanvas();
            }
            if (CardOf(key) is null) { await NotOnCanvas(); return; }
            CanvasFlash = key;
            Notify();
            return;
        }
        if (hit.Path is { } path) await JumpTo(path);
    }

    /// <summary>The card of a file brought to the middle and ringed. The folders it is in are opened first (one step of 復原); if
    /// that would pass 5,000 cards, C5 A asks first and the jump goes on after the answer.</summary>
    private async Task<bool> JumpTo(string fullPath)
    {
        if (Content is not { } c || _canvasChanges is null) return false;
        string want = ProjectCanvas.NormalPath(fullPath);
        int Find() => Canvas is { } l ? Enumerable.Range(0, l.Cards.Count).FirstOrDefault(i => l.Cards[i].Path is { } p && ProjectCanvas.NormalPath(p) == want, -1) : -1;
        int at = Find();
        if (at < 0 && Canvas is { } now)
        {
            var root = c.Roots.Where(r => ExplorerPaths.Within(fullPath, r.Path)).OrderByDescending(r => r.Path.Length).FirstOrDefault();
            if (root is null) return await NotOnCanvas();
            var chain = new List<string> { ProjectCanvas.RootKey(root.Id.Value) };
            string top = ProjectCanvas.NormalPath(root.Path);
            var inner = new List<string>();
            for (string? d = Path.GetDirectoryName(fullPath.TrimEnd('\\')); d is not null && ProjectCanvas.NormalPath(d) != top && ExplorerPaths.Within(d, root.Path); d = Path.GetDirectoryName(d))
                inner.Add(ProjectCanvas.KeyOf(d, _canvasAssets));
            inner.Reverse();
            chain.AddRange(inner);
            // C5 A: the first folded folder on the way that would pass 5,000 cards is asked about first
            foreach (string k in chain)
                if (CardOf(k) is { Folded: true } folded && folded.Inside > 0 && now.Cards.Count + folded.Inside > ProjectCanvas.MaxCards)
                {
                    _canvasPendingJump = fullPath;
                    CanvasRoomAsk = k;
                    Notify();
                    return false;
                }
            var open = chain.Where(k => CardOf(k) is not { Folded: false }).ToDictionary(k => k, _ => true);
            if (open.Count > 0)
            {
                _canvasChanges.SetOpen(open);
                ScheduleCanvasSave();
                await LoadCanvas();
            }
            at = Find();
            if (at < 0 && Canvas is { FoldedForRoom: > 0 } after)
            {
                // a folder on the way was folded for room: ask about it
                var stuck = chain.LastOrDefault(k => after.IndexOf(k) is >= 0 and var i && after.Cards[i].ForRoom);
                if (stuck is not null)
                {
                    _canvasPendingJump = fullPath;
                    CanvasRoomAsk = stuck;
                    Notify();
                    return false;
                }
            }
        }
        if (at < 0) return await NotOnCanvas();
        CanvasFlash = Canvas!.Cards[at].Key;
        Notify();
        return true;
    }

    /// <summary>After the C5 A answer: the jump that was waiting for it goes on (yes), or is dropped (no).</summary>
    private async Task GoOnJumping(bool answeredYes)
    {
        var path = _canvasPendingJump;
        _canvasPendingJump = null;
        if (answeredYes && path is not null) await JumpTo(path);
    }

    // ------------------------------------------------------------------ D2, D3 A: pictures and first lines

    private static string PictureKey(CanvasCard card) => card.Key + "|" + card.Modified.Ticks.ToString(CultureInfo.InvariantCulture) + "|" + card.Size.ToString(CultureInfo.InvariantCulture);

    /// <summary>The picture of a card when it is ready (null: not yet, or none).</summary>
    public IImage? CanvasPicture(CanvasCard card) => _canvasPics.TryGetValue(PictureKey(card), out var p) ? p : null;

    /// <summary>A text card's first lines when they are read (null: not yet, or none).</summary>
    public string? CanvasFirstLines(CanvasCard card) => _canvasLines.TryGetValue(PictureKey(card), out var t) ? t : null;

    /// <summary>Pictures and first lines asked for (tests).</summary>
    public int CanvasPicturesAsked { get; private set; }

    /// <summary>The camera stopped: pictures for these cards (on screen) are made in the background, at most
    /// <see cref="CanvasMaxAsking"/> at a time; the preview service does at most 2 at once and keeps them.</summary>
    public void WantCanvasPictures(IEnumerable<CanvasCard> cards)
    {
        if (Canvas is null) return;
        _canvasPicsCancel ??= new CancellationTokenSource();
        var cancel = _canvasPicsCancel.Token;
        foreach (var card in cards)
        {
            if (_canvasAsking.Count >= CanvasMaxAsking) break;
            if (card.Kind != "file" || card.Missing || card.Path is not { } path) continue;
            string key = PictureKey(card);
            if (_canvasPics.ContainsKey(key) || _canvasLines.ContainsKey(key) || _canvasNone.Contains(key) || !_canvasAsking.Add(key)) continue;
            CanvasPicturesAsked++;
            bool text = CanvasTextTypes.Contains(Path.GetExtension(path));
            _ = text ? ReadFirstLines(key, path, cancel) : MakePicture(key, path, cancel);
        }
    }

    private async Task MakePicture(string key, string path, CancellationToken cancel)
    {
        IImage? pic = null;
        try
        {
            if (PreviewService.KindOf(path) is not null && PreviewService.OnLocalDisk(path)
                && await Task.Run(() => ExplorerLister.ItemAt(path), cancel) is { IsFolder: false } item)
                pic = await Files.Picture(item, PreviewService.Thumb, cancel);
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or UnauthorizedAccessException) { }
        Done(key, pic, null, cancel);
    }

    private async Task ReadFirstLines(string key, string path, CancellationToken cancel)
    {
        string? lines = null;
        try { lines = await Task.Run(() => FirstLinesOf(path), cancel); }
        catch (Exception e) when (e is OperationCanceledException or IOException or UnauthorizedAccessException) { }
        Done(key, null, lines, cancel);
    }

    private void Done(string key, IImage? pic, string? lines, CancellationToken cancel)
    {
        void Keep()
        {
            _canvasAsking.Remove(key);
            if (cancel.IsCancellationRequested) return;
            if (pic is not null)
            {
                _canvasPics[key] = pic;
                _canvasPicOrder.Enqueue(key);
                while (_canvasPicOrder.Count > CanvasMaxPictures && _canvasPicOrder.TryDequeue(out var old)) _canvasPics.Remove(old);
            }
            else if (lines is not null) _canvasLines[key] = lines;
            else _canvasNone.Add(key);
            CanvasPictureReady?.Invoke();
        }
        if (Dispatcher.UIThread.CheckAccess()) Keep();
        else Dispatcher.UIThread.Post(Keep);
    }

    /// <summary>D3 A: the first <see cref="CanvasFirstLineCount"/> lines of a text file, from its first 4 KB (null: empty or not text).
    /// Off the UI thread.</summary>
    public static string? FirstLinesOf(string path)
    {
        if (!PreviewService.OnLocalDisk(path)) return null;
        var buffer = new byte[CanvasFirstBytes];
        int read;
        using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan))
            read = s.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        if (read == 0) return null;
        var span = buffer.AsSpan(0, read);
        if (span.IndexOf((byte)0) >= 0 && !(read >= 2 && (span[0] == 0xFF && span[1] == 0xFE || span[0] == 0xFE && span[1] == 0xFF))) return null;          // not text
        string text;
        if (read >= 2 && span[0] == 0xFF && span[1] == 0xFE) text = Encoding.Unicode.GetString(span[2..]);
        else if (read >= 2 && span[0] == 0xFE && span[1] == 0xFF) text = Encoding.BigEndianUnicode.GetString(span[2..]);
        else text = new UTF8Encoding(false, false).GetString(span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? span[3..] : span);
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Take(CanvasFirstLineCount)
            .Select(l => l.Replace("\t", "  ").TrimEnd()).Select(l => l.Length > 80 ? l[..80] : l).ToList();
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return lines.Count == 0 ? null : string.Join('\n', lines);
    }

    /// <summary>Another project, or the canvas closed: what was being made is dropped (the pictures stay in the preview service).</summary>
    private void ForgetCanvasFinds()
    {
        _canvasFind?.Cancel();
        _canvasPicsCancel?.Cancel();
        _canvasPicsCancel = null;
        _canvasPics.Clear();
        _canvasPicOrder.Clear();
        _canvasLines.Clear();
        _canvasAsking.Clear();
        _canvasNone.Clear();
        _canvasFilter = [];
        _canvasPendingJump = null;
        CanvasFindOpen = false;
        CanvasQuery = "";
        CanvasHits = [];
        CanvasHitAt = -1;
        CanvasFinding = false;
    }
}
