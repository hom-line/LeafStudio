namespace DuplexScanPDF.Collection;

/// <summary>The document being put together (S4_2_REPAIR_SPEC 3.1): its pages in output order, the supplement
/// pages waiting to be inserted, the objects drawn on pages, and the undo history. No user interface, no files:
/// every operation only changes these lists (a deleted page's file is never touched).
/// The behaviour is the Tk version's (_move_uids_to_slot, _insert_supp_items, batch_delete, batch_copy,
/// _push_history / undo / redo / reset_preview); app/Collection.Tests compares each with tools/s42_reference.py.
/// Not thread-safe: use it from one thread (the UI thread).</summary>
public sealed class DocumentModel
{
    /// <summary>HISTORY_LIMIT of the Tk version.</summary>
    public const int HistoryLimit = 30;

    private List<PageItem> _pages = [];
    private List<PageItem> _supplement = [];
    private readonly List<PageObject> _objects = [];
    private int _currentPage = 1;
    private Dictionary<string, PageOcrLayer> _ocrLayers = new(StringComparer.Ordinal);

    private sealed record Snapshot(
        PageItem[] Pages,
        PageItem[] Supplement,
        PageObject[] Objects,
        int CurrentPage,
        Dictionary<string, PageOcrLayer> OcrLayers
    );

    private readonly List<Snapshot> _undoStack = [];
    private readonly List<Snapshot> _redoStack = [];
    private Snapshot? _initialSnapshot;

    public IReadOnlyList<PageItem> Pages => _pages;
    public IReadOnlyList<PageItem> Supplement => _supplement;
    public IReadOnlyList<PageObject> Objects => _objects;

    /// <summary>S4.8b2 (D247 A, spec 2.3): the OCR lines the user checked in ③ and asked to export as a hidden search
    /// layer, by page Uid. Part of every undo step; a page deleted or rotated / mirrored loses its layer in that same
    /// step (its lines no longer match the page); a duplicated page does not get one.</summary>
    public IReadOnlyDictionary<string, PageOcrLayer> OcrLayers => _ocrLayers;

    /// <summary>1-based, as the Tk version's current_page; 1 when there are no pages.</summary>
    public int CurrentPage => _currentPage;

    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;

    /// <summary>Raised after every change of pages, supplement, objects or the current page.</summary>
    public event Action? Changed;

    public long Revision { get; private set; }

    private void OnChanged()
    {
        Revision++;
        Changed?.Invoke();
    }

    /// <summary>A new document: these pages and supplement pages, no objects, current page 1, empty history.
    /// This state is what <see cref="Reset"/> goes back to.</summary>
    public void Load(IReadOnlyList<PageItem> pages, IReadOnlyList<PageItem> supplement)
    {
        _pages = [.. pages];
        _supplement = [.. supplement];
        _objects.Clear();
        _ocrLayers = new(StringComparer.Ordinal);
        _currentPage = 1;
        _undoStack.Clear();
        _redoStack.Clear();
        _initialSnapshot = new Snapshot([.. _pages], [.. _supplement], [.. _objects], _currentPage, new Dictionary<string, PageOcrLayer>(_ocrLayers, StringComparer.Ordinal));
        OnChanged();
    }

    /// <summary>Replaces the supplement pages (another supplement folder was chosen). Not an undo step.</summary>
    public void SetSupplement(IReadOnlyList<PageItem> supplement)
    {
        _supplement = [.. supplement];
        // Reset goes back to the pages as loaded with ALL of this folder's pages waiting again
        if (_initialSnapshot is not null) _initialSnapshot = _initialSnapshot with { Supplement = [.. _supplement] };
        OnChanged();
    }

    /// <summary>Clamped to 1..Pages.Count. Not an undo step.</summary>
    public void SetCurrentPage(int page)
    {
        int clamped = _pages.Count > 0 ? Math.Clamp(page, 1, _pages.Count) : 1;
        _currentPage = clamped;
        OnChanged();
    }

    /// <summary>_move_uids_to_slot: the pages with these uids, in their document order, are moved so that they start
    /// at <paramref name="slot"/> counted in the list BEFORE the move (0..Pages.Count). The current page becomes the
    /// first moved page. Returns false, and records no undo step, when the slot is out of range, no uid matches, or
    /// the order would not change.</summary>
    public bool Move(IReadOnlyList<string> uids, int slot)
    {
        if (slot < 0 || slot > _pages.Count) return false;
        var movingSet = new HashSet<string>(uids, StringComparer.Ordinal);
        var moving = _pages.Where(p => movingSet.Contains(p.Uid)).ToList();
        if (moving.Count == 0) return false;

        int before = 0;
        for (int i = 0; i < slot; i++)
        {
            if (movingSet.Contains(_pages[i].Uid)) before++;
        }
        int insertAt = slot - before;

        var rest = _pages.Where(p => !movingSet.Contains(p.Uid)).ToList();
        var updated = new List<PageItem>(rest.Count + moving.Count);
        updated.AddRange(rest.Take(insertAt));
        updated.AddRange(moving);
        updated.AddRange(rest.Skip(insertAt));

        bool orderChanged = false;
        for (int i = 0; i < _pages.Count; i++)
        {
            if (_pages[i].Uid != updated[i].Uid)
            {
                orderChanged = true;
                break;
            }
        }
        if (!orderChanged) return false;

        PushHistory();
        _pages = updated;
        _currentPage = insertAt + 1;
        OnChanged();
        return true;
    }

    /// <summary>_insert_supp_items: the supplement pages with these uids, in supplement order, are inserted at
    /// <paramref name="slot"/> (clamped to 0..Pages.Count) with origin "supplement" and the same uids, and leave the
    /// supplement list. The current page becomes slot + 1. False (no undo step) when no uid matches.</summary>
    public bool InsertSupplement(IReadOnlyList<string> uids, int slot)
    {
        var uidSet = new HashSet<string>(uids, StringComparer.Ordinal);
        var selected = _supplement.Where(p => uidSet.Contains(p.Uid)).ToList();
        if (selected.Count == 0) return false;

        slot = Math.Clamp(slot, 0, _pages.Count);
        PushHistory();
        for (int offset = 0; offset < selected.Count; offset++)
        {
            var pg = selected[offset] with { Origin = "supplement" };
            _pages.Insert(slot + offset, pg);
        }
        _supplement.RemoveAll(p => uidSet.Contains(p.Uid));
        _currentPage = slot + 1;
        OnChanged();
        return true;
    }

    /// <summary>batch_delete: removes these pages and the objects on them. Refused with CollectionException
    /// KEEP_ONE_PAGE when the number of DISTINCT uids given is at least the page count (the Tk rule, even when
    /// some uids match nothing). The current page is lowered to the new page count when it was beyond it.
    /// No uids: nothing happens, no undo step.</summary>
    public void Delete(IReadOnlyList<string> uids)
    {
        if (uids.Count == 0) return;
        var distinctUids = new HashSet<string>(uids, StringComparer.Ordinal);
        if (distinctUids.Count == 0) return;

        if (distinctUids.Count >= _pages.Count)
        {
            throw new CollectionException("KEEP_ONE_PAGE");
        }

        PushHistory();
        _pages.RemoveAll(p => distinctUids.Contains(p.Uid));
        _objects.RemoveAll(o => distinctUids.Contains(o.PageUid));
        foreach (string uid in distinctUids) _ocrLayers.Remove(uid);
        _currentPage = Math.Min(_currentPage, _pages.Count);
        OnChanged();
    }

    /// <summary>batch_copy: copies of these pages (document order; new uids, origin "copy") are inserted right after
    /// the last selected page; each copy gets copies of its original's objects (new ids). Returns the uids of the
    /// copies in order. No matching uid: empty list, no undo step.</summary>
    public IReadOnlyList<string> Duplicate(IReadOnlyList<string> uids)
    {
        if (uids.Count == 0) return [];
        var uidSet = new HashSet<string>(uids, StringComparer.Ordinal);
        var selected = _pages.Where(p => uidSet.Contains(p.Uid)).ToList();
        if (selected.Count == 0) return [];

        PushHistory();
        int last = _pages.Select((p, i) => (p, i)).Where(t => uidSet.Contains(t.p.Uid)).Max(t => t.i);
        var copies = new List<PageItem>(selected.Count);
        foreach (var p in selected)
        {
            copies.Add(p with { Uid = Guid.NewGuid().ToString("N"), Origin = "copy" });
        }
        _pages.InsertRange(last + 1, copies);

        for (int i = 0; i < selected.Count; i++)
        {
            var orig = selected[i];
            var copy = copies[i];
            var pageObjs = _objects.Where(o => o.PageUid == orig.Uid).ToList();
            foreach (var obj in pageObjs)
            {
                _objects.Add(obj with { Id = Guid.NewGuid().ToString("N"), PageUid = copy.Uid });
            }
        }

        OnChanged();
        return copies.Select(p => p.Uid).ToList();
    }

    /// <summary>Adds an object (clamped) on a page of the document. BAD_ARGUMENT when the page uid, kind, shape, brush
    /// or stroke style is unknown, a stroke or mosaic has no points, a number is not finite, or the id is already used.</summary>
    public void AddObject(PageObject item)
    {
        ValidateObject(item, checkIdUnique: true);
        PushHistory();
        _objects.Add(item.Clamped());
        if (item.IsPatch) KeepPatchesBelow();
        OnChanged();
    }

    /// <summary>S4.3a: adds several objects as ONE undo step (pasting, or a test filling pages); each is checked as by
    /// <see cref="AddObject"/> before any is added. No objects: nothing happens.</summary>
    public void AddObjects(IReadOnlyList<PageObject> items)
    {
        if (items.Count == 0) return;
        var ids = new HashSet<string>(_objects.Select(o => o.Id), StringComparer.Ordinal);
        foreach (var item in items)
        {
            ValidateObject(item, checkIdUnique: false);
            if (!ids.Add(item.Id)) throw new CollectionException("BAD_ARGUMENT");
        }
        PushHistory();
        _objects.AddRange(items.Select(o => o.Clamped()));
        if (items.Any(o => o.IsPatch)) KeepPatchesBelow();
        OnChanged();
    }

    /// <summary>Replaces the object with the same id (clamped). BAD_ARGUMENT when there is none.</summary>
    public void UpdateObject(PageObject item)
    {
        int index = _objects.FindIndex(o => o.Id == item.Id);
        if (index < 0)
        {
            throw new CollectionException("BAD_ARGUMENT");
        }
        ValidateObject(item, checkIdUnique: false);
        PushHistory();
        _objects[index] = item.Clamped();
        if (item.IsPatch) KeepPatchesBelow();
        OnChanged();
    }

    /// <summary>S4.14a: removes, replaces and adds objects as ONE undo step (grouping, a group becoming a text or a
    /// formula, calibrating several strokes). Every id in <paramref name="remove"/> and <paramref name="update"/> must
    /// exist, an id may appear only once across the three lists, and each new or changed object is checked as by
    /// <see cref="AddObject"/>; otherwise BAD_ARGUMENT and nothing changes. Updated objects keep their place; added
    /// ones go on top. False (no undo step) when all three lists are empty.</summary>
    public bool Apply(IReadOnlyList<string> remove, IReadOnlyList<PageObject> update, IReadOnlyList<PageObject> add)
        => Apply(remove, update, add, [], []);

    /// <summary>S4.8b2: <see cref="Apply(IReadOnlyList{string}, IReadOnlyList{PageObject}, IReadOnlyList{PageObject})"/>
    /// that also sets (adds or replaces) and removes OCR layers in the SAME undo step (a corrected line: patch, text and
    /// the updated layer). A layer's page must be in the document and a page may appear once across both layer lists;
    /// otherwise BAD_ARGUMENT and nothing changes. False (no undo step) when all five lists are empty.</summary>
    public bool Apply(IReadOnlyList<string> remove, IReadOnlyList<PageObject> update, IReadOnlyList<PageObject> add,
        IReadOnlyList<PageOcrLayer> setLayers, IReadOnlyList<string> removeLayers)
    {
        if (remove.Count == 0 && update.Count == 0 && add.Count == 0 && setLayers.Count == 0 && removeLayers.Count == 0) return false;
        var layerPages = new HashSet<string>(StringComparer.Ordinal);
        foreach (var layer in setLayers)
            if (layer is null || !ValidLayer(layer) || !layerPages.Add(layer.PageUid)) throw new CollectionException("BAD_ARGUMENT");
        foreach (string uid in removeLayers)
            if (!_ocrLayers.ContainsKey(uid) || !layerPages.Add(uid)) throw new CollectionException("BAD_ARGUMENT");
        var existing = new HashSet<string>(_objects.Select(o => o.Id), StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in remove)
            if (!existing.Contains(id) || !seen.Add(id)) throw new CollectionException("BAD_ARGUMENT");
        foreach (var item in update)
        {
            if (!existing.Contains(item.Id) || !seen.Add(item.Id)) throw new CollectionException("BAD_ARGUMENT");
            ValidateObject(item, checkIdUnique: false);
        }
        foreach (var item in add)
        {
            if (existing.Contains(item.Id) || !seen.Add(item.Id)) throw new CollectionException("BAD_ARGUMENT");
            ValidateObject(item, checkIdUnique: false);
        }
        PushHistory();
        var changed = update.ToDictionary(o => o.Id, o => o.Clamped(), StringComparer.Ordinal);
        var removed = new HashSet<string>(remove, StringComparer.Ordinal);
        for (int i = 0; i < _objects.Count; i++)
            if (changed.TryGetValue(_objects[i].Id, out var c)) _objects[i] = c;
        _objects.RemoveAll(o => removed.Contains(o.Id));
        _objects.AddRange(add.Select(o => o.Clamped()));
        if (update.Any(o => o.IsPatch) || add.Any(o => o.IsPatch)) KeepPatchesBelow();
        foreach (var layer in setLayers) _ocrLayers[layer.PageUid] = layer;
        foreach (string uid in removeLayers) _ocrLayers.Remove(uid);
        OnChanged();
        return true;
    }

    /// <summary>S4.8b2: adds or replaces one page's checked OCR layer as an undo step. BAD_ARGUMENT for an unknown page,
    /// an empty or non-positive picture size, or a line whose corners are not four finite numbers each. False (no
    /// step) when the same layer (same version, languages and lines object) is already there.</summary>
    public bool SetOcrLayer(PageOcrLayer layer)
    {
        if (layer is null || !ValidLayer(layer)) throw new CollectionException("BAD_ARGUMENT");
        if (_ocrLayers.TryGetValue(layer.PageUid, out var old) && old == layer) return false;
        PushHistory();
        _ocrLayers[layer.PageUid] = layer;
        OnChanged();
        return true;
    }

    /// <summary>S4.8b2: removes a page's checked OCR layer as an undo step; false (no step) when it has none.</summary>
    public bool RemoveOcrLayer(string pageUid)
    {
        if (!_ocrLayers.ContainsKey(pageUid)) return false;
        PushHistory();
        _ocrLayers.Remove(pageUid);
        OnChanged();
        return true;
    }

    private bool ValidLayer(PageOcrLayer layer) =>
        _pages.Any(p => p.Uid == layer.PageUid)
        && layer.Result is { Width: > 0, Height: > 0, Lines: not null }
        && layer.Result.Lines.All(l => l is not null && l.Text is not null && l.X is { Count: 4 } && l.Y is { Count: 4 }
                                       && l.X.All(double.IsFinite) && l.Y.All(double.IsFinite));

    /// <summary>False (no undo step) when there is no such object.</summary>
    public bool RemoveObject(string id)
    {
        int index = _objects.FindIndex(o => o.Id == id);
        if (index < 0)
        {
            return false;
        }
        PushHistory();
        _objects.RemoveAt(index);
        OnChanged();
        return true;
    }

    /// <summary>S4.3a _change_page_transform: these pages (document order) are turned by <paramref name="rotate"/>
    /// (0, 90, 180 or 270 clockwise) and / or mirrored (<paramref name="mirror"/> "h" or "v") in display coordinates
    /// (<see cref="PageTransform.Next(PageItem, int, string?)"/>); the objects on them follow
    /// (<see cref="PageTransform.Object(PageObject, int, string?)"/>). One undo step; returns the number of pages
    /// turned (0: no uid matches, no step). BAD_ARGUMENT for another angle or mirror.</summary>
    public int Transform(IReadOnlyList<string> uids, int rotate, string? mirror = null)
    {
        if ((rotate % 360 + 360) % 360 % 90 != 0 || mirror is not (null or "h" or "v")) throw new CollectionException("BAD_ARGUMENT", "transform");
        var set = new HashSet<string>(uids, StringComparer.Ordinal);
        if (!_pages.Any(p => set.Contains(p.Uid))) return 0;
        PushHistory();
        int count = 0;
        for (int i = 0; i < _pages.Count; i++)
        {
            if (!set.Contains(_pages[i].Uid)) continue;
            _pages[i] = PageTransform.Next(_pages[i], rotate, mirror);
            count++;
        }
        for (int i = 0; i < _objects.Count; i++)
            if (set.Contains(_objects[i].PageUid)) _objects[i] = PageTransform.Object(_objects[i], rotate, mirror);
        foreach (string uid in set) _ocrLayers.Remove(uid);
        OnChanged();
        return count;
    }

    /// <summary>The layer operations of <see cref="Reorder"/>.</summary>
    public static readonly IReadOnlyList<string> LayerOperations = ["front", "back", "up", "down"];

    /// <summary>S4.3a _layer_reorder: the objects of page <paramref name="pageUid"/> with these ids go to the top
    /// ("front"), the bottom ("back"), one place up or one place down, keeping their order among themselves; the
    /// objects of other pages keep their places in the list. False (no undo step) when nothing moves.
    /// BAD_ARGUMENT for another operation.</summary>
    public bool Reorder(string pageUid, IReadOnlyList<string> ids, string operation)
    {
        var changed = PatchesBelow(Reordered(_objects, pageUid, ids, operation));
        if (changed.Select(o => o.Id).SequenceEqual(_objects.Select(o => o.Id))) return false;
        PushHistory();
        _objects.Clear();
        _objects.AddRange(changed);
        OnChanged();
        return true;
    }

    /// <summary>_layer_reorder on a list (a new list; the given one is not changed).</summary>
    public static IReadOnlyList<PageObject> Reordered(IReadOnlyList<PageObject> objects, string pageUid, IReadOnlyList<string> ids, string operation)
    {
        if (!LayerOperations.Contains(operation)) throw new CollectionException("BAD_ARGUMENT", "layer");
        var items = objects.ToList();
        var positions = Enumerable.Range(0, items.Count).Where(i => items[i].PageUid == pageUid).ToList();
        if (positions.Count == 0) return items;
        var page = positions.Select(i => items[i]).ToList();
        var set = new HashSet<string>(ids, StringComparer.Ordinal);
        if (!page.Any(o => set.Contains(o.Id))) return items;
        switch (operation)
        {
            case "front":
                page = [.. page.Where(o => !set.Contains(o.Id)), .. page.Where(o => set.Contains(o.Id))];
                break;
            case "back":
                page = [.. page.Where(o => set.Contains(o.Id)), .. page.Where(o => !set.Contains(o.Id))];
                break;
            case "up":
                for (int i = page.Count - 2; i >= 0; i--)
                    if (set.Contains(page[i].Id) && !set.Contains(page[i + 1].Id)) (page[i], page[i + 1]) = (page[i + 1], page[i]);
                break;
            default:
                for (int i = 1; i < page.Count; i++)
                    if (set.Contains(page[i].Id) && !set.Contains(page[i - 1].Id)) (page[i], page[i - 1]) = (page[i - 1], page[i]);
                break;
        }
        for (int k = 0; k < positions.Count; k++) items[positions[k]] = page[k];
        return items;
    }

    /// <summary>S4.8b2 (D251 A, spec 2.5): the <see cref="PageObject.PatchAsset"/> ids used by the objects now, by the
    /// state <see cref="Reset"/> goes back to, and by every undo and redo step: what <see cref="PatchStore"/> must
    /// keep and count. A step that left the history (the oldest beyond <see cref="HistoryLimit"/>, or a redo branch
    /// cleared by a new step) no longer counts.</summary>
    public IReadOnlySet<string> ReferencedPatchAssets()
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        void From(IEnumerable<PageObject> objects)
        {
            foreach (var o in objects)
                if (o.IsPatch) ids.Add(o.PatchAsset);
        }
        From(_objects);
        if (_initialSnapshot is not null) From(_initialSnapshot.Objects);
        foreach (var snap in _undoStack) From(snap.Objects);
        foreach (var snap in _redoStack) From(snap.Objects);
        return ids;
    }

    /// <summary>S4.8b2: each page's patches go below its other objects, keeping their order among themselves (oldest
    /// first) and the order of the rest; other pages' objects keep their places.</summary>
    private void KeepPatchesBelow()
    {
        var ordered = PatchesBelow(_objects);
        _objects.Clear();
        _objects.AddRange(ordered);
    }

    private static IReadOnlyList<PageObject> PatchesBelow(IReadOnlyList<PageObject> objects)
    {
        if (!objects.Any(o => o.IsPatch)) return objects;
        var items = objects.ToList();
        foreach (var page in items.Select((o, i) => (o.PageUid, i)).GroupBy(t => t.PageUid, StringComparer.Ordinal))
        {
            var positions = page.Select(t => t.i).ToList();
            var onPage = positions.Select(i => objects[i]).ToList();
            if (!onPage.Any(o => o.IsPatch)) continue;
            var sorted = onPage.Where(o => o.IsPatch).Concat(onPage.Where(o => !o.IsPatch)).ToList();
            for (int k = 0; k < positions.Count; k++) items[positions[k]] = sorted[k];
        }
        return items;
    }

    /// <summary>Back to the state before the last recorded step; false when there is none.
    /// At most <see cref="HistoryLimit"/> steps are kept; a new step clears what could be redone.</summary>
    public bool Undo()
    {
        if (_undoStack.Count == 0) return false;
        _redoStack.Add(new Snapshot([.. _pages], [.. _supplement], [.. _objects], _currentPage, new Dictionary<string, PageOcrLayer>(_ocrLayers, StringComparer.Ordinal)));
        var snap = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);
        RestoreSnapshot(snap);
        OnChanged();
        return true;
    }

    public bool Redo()
    {
        if (_redoStack.Count == 0) return false;
        _undoStack.Add(new Snapshot([.. _pages], [.. _supplement], [.. _objects], _currentPage, new Dictionary<string, PageOcrLayer>(_ocrLayers, StringComparer.Ordinal)));
        var snap = _redoStack[^1];
        _redoStack.RemoveAt(_redoStack.Count - 1);
        RestoreSnapshot(snap);
        OnChanged();
        return true;
    }

    /// <summary>reset_preview: back to the state <see cref="Load"/> made, itself an undo step.</summary>
    public void Reset()
    {
        if (_initialSnapshot is null) return;
        PushHistory();
        RestoreSnapshot(_initialSnapshot);
        OnChanged();
    }

    private void PushHistory()
    {
        _undoStack.Add(new Snapshot([.. _pages], [.. _supplement], [.. _objects], _currentPage, new Dictionary<string, PageOcrLayer>(_ocrLayers, StringComparer.Ordinal)));
        if (_undoStack.Count > HistoryLimit)
        {
            _undoStack.RemoveAt(0);
        }
        _redoStack.Clear();
    }

    private void RestoreSnapshot(Snapshot snap)
    {
        _pages = [.. snap.Pages];
        _supplement = [.. snap.Supplement];
        _objects.Clear();
        _objects.AddRange(snap.Objects);
        _ocrLayers = new Dictionary<string, PageOcrLayer>(snap.OcrLayers, StringComparer.Ordinal);
        _currentPage = _pages.Count > 0 ? Math.Clamp(snap.CurrentPage, 1, _pages.Count) : 1;
    }

    private void ValidateObject(PageObject item, bool checkIdUnique)
    {
        if (string.IsNullOrEmpty(item.PageUid) || !_pages.Any(p => p.Uid == item.PageUid))
        {
            throw new CollectionException("BAD_ARGUMENT");
        }
        if (!PageObject.Kinds.Contains(item.Kind))
        {
            throw new CollectionException("BAD_ARGUMENT");
        }
        if ((item.Kind == "ink" && item.Brush is not ("pen" or "pencil" or "highlighter"))
            || (item.Kind == "mosaic" && item.Brush != "mosaic")
            || (item.Kind is "ink" or "mosaic" && item.Points is not { Count: > 0 }))
        {
            throw new CollectionException("BAD_ARGUMENT");
        }
        if (item.Text is null || item.FontFamily is null || item.TextColor is null || item.Background is null || item.Brush is null)
        {
            throw new CollectionException("BAD_ARGUMENT");
        }
        if (!item.HasFiniteNumbers())
        {
            throw new CollectionException("BAD_ARGUMENT");
        }
        if (item.Kind == "shape" && !PageObject.Shapes.Contains(item.Shape))
        {
            throw new CollectionException("BAD_ARGUMENT");
        }
        if (!PageObject.StrokeStyles.Contains(item.StrokeStyle))
        {
            throw new CollectionException("BAD_ARGUMENT");
        }
        // S4.8b2: a patch is a picture with a file; a correction names a line with a real box
        if (item.PatchAsset is null || (item.IsPatch && (item.Kind != "image" || string.IsNullOrEmpty(item.Path)))
            || (item.Correction is { } correction && !correction.IsValid))
        {
            throw new CollectionException("BAD_ARGUMENT");
        }
        if (checkIdUnique && _objects.Any(o => o.Id == item.Id))
        {
            throw new CollectionException("BAD_ARGUMENT");
        }
    }
}
