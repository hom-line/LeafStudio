using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.Index;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.Ink;

/// <summary>A new stroke as the canvas recorded it: page coordinates and the pen's pressure (mouse 0.5, as WPF).</summary>
public sealed record StrokeInput(IReadOnlyList<InkSample> Samples, string Style, string Color, double Thickness, double Opacity,
    DateTimeOffset StartedUtc, int DurationMilliseconds);

/// <summary>S4.6a + S4.6b1 + S4.6b2: the note being edited in the handwriting editor (D202, D204, D207, D208, D209). Holds the
/// note as the editor read it (the snapshot for a conflict copy), the page list being edited, undo and redo.
///
/// Pages and element lists are never changed in place: every edit puts a new list (or a new page) in their place, so an
/// undo step is just the page list as it was, and a save can read the lists off the UI thread. Opens only what
/// test_notes itself can edit (RequireSupported: every page one visible, unlocked layer with text, ink and image
/// elements), so nothing is dropped. Pure (no Avalonia).</summary>
public sealed partial class InkEditSession
{
    /// <summary>One undo step: the pages (and anchors) as they were, and the page the change was on.</summary>
    private sealed record State(List<NotePage> Pages, List<TextAudioAnchor>? Anchors, Guid Focus, int FocusIndex);

    private List<NotePage> _pages;
    private List<TextAudioAnchor>? _anchors;
    private readonly List<NotePage> _original;
    private readonly List<TextAudioAnchor>? _originalAnchors;
    private readonly Stack<State> _undo = new();
    private Stack<State> _redo = new();
    /// <summary>The redo steps the open gesture's first change put aside: back when the gesture leaves no step.</summary>
    private Stack<State>? _gestureRedo;
    private bool _dirty;
    /// <summary>S4.6d1: anchors this editor added from its own recordings (the writer accepts these new ones).</summary>
    private readonly List<TextAudioAnchor> _recorded = [];
    private State? _gesture;
    private bool _gesturePushed;

    private InkEditSession(NoteIndexEntry entry, NoteTextSnapshot snapshot)
    {
        Entry = entry;
        Snapshot = snapshot;
        _original = snapshot.Document.Pages.Select(NotePageWriter.ClonePage).ToList();
        _originalAnchors = snapshot.Document.TextAudioAnchors?.ToList();
        _pages = [.. _original];
        _anchors = _originalAnchors;
    }

    public NoteIndexEntry Entry { get; }
    public NoteTextSnapshot Snapshot { get; }

    /// <summary>The note as read from the file (not the edit).</summary>
    public NoteDocument Document => Snapshot.Document;

    public int PageCount => _pages.Count;

    /// <summary>Reads the note (hash checked by the index) and checks that it can be edited. Null and a reason
    /// (<c>ink.unsupported.*</c> key) when it cannot.</summary>
    public static InkEditSession? Open(NoteIndexEntry entry, out string? unsupported)
    {
        var loaded = NoteFiles.LoadVerified(entry);
        var snapshot = new NoteTextSnapshot { Document = loaded.Document, Assets = loaded.Assets };
        unsupported = Unsupported(loaded.Document);
        return unsupported is null ? new InkEditSession(entry, snapshot) : null;
    }

    /// <summary>test_notes MainWindow.RequireSupported, as a key instead of an exception.</summary>
    public static string? Unsupported(NoteDocument doc)
    {
        if (doc.Pages.Count == 0) return "ink.unsupported.no_pages";
        foreach (var page in doc.Pages)
        {
            if (page.Layers.Count != 1 || !page.Layers[0].IsVisible || page.Layers[0].IsLocked) return "ink.unsupported.layers";
            if (page.Layers[0].Elements.Any(e => e is not (TextElement or InkElement or ImageElement))) return "ink.unsupported.elements";
        }
        return null;
    }

    /// <summary>The page as edited so far (do not change it).</summary>
    public NotePage Page(int index) => _pages[index];

    public int IndexOf(Guid pageId) => _pages.FindIndex(p => p.Id == pageId);

    /// <summary>The page's elements as edited so far (do not change the list).</summary>
    public IReadOnlyList<NoteElement> Elements(int page) => _pages[page].Layers[0].Elements;

    public IEnumerable<InkElement> Ink(int page) => Elements(page).OfType<InkElement>();

    /// <summary>The anchors as edited so far (a deleted page drops its own).</summary>
    public IReadOnlyList<TextAudioAnchor>? Anchors => _anchors;

    /// <summary>Something was changed since opening (stays true after undoing back, as in test_notes).</summary>
    public bool IsDirty => _dirty;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    // ------------------------------------------------------------------ the page list (never changed in place)
    private State Capture(int focus) => new(_pages, _anchors, focus >= 0 && focus < _pages.Count ? _pages[focus].Id : Guid.Empty, focus);

    /// <summary>Records an undo step for a change on <paramref name="focus"/> (inside a drag: once, on the first change).</summary>
    private void Record(int focus)
    {
        if (_gesture is not null)
        {
            if (_gesturePushed) return;
            _undo.Push(_gesture);
            _gestureRedo = _redo;
            _redo = new();
            _gesturePushed = true;
            _dirty = true;
            return;
        }
        _undo.Push(Capture(focus));
        _redo.Clear();
        _dirty = true;
    }

    /// <summary>Puts a new element list on a page (the old page and list stay as they were, for undo).</summary>
    private void SetElements(int page, List<NoteElement> elements)
    {
        var pages = new List<NotePage>(_pages) { [page] = WithElements(_pages[page], elements) };
        _pages = pages;
    }

    private static NotePage WithElements(NotePage page, List<NoteElement> elements)
    {
        var copy = CopyPage(page);
        copy.Layers[0].Elements = elements;
        return copy;
    }

    /// <summary>A new page object with the same values (the element lists are shared: they are never changed).</summary>
    private static NotePage CopyPage(NotePage p) => new()
    {
        Id = p.Id, Name = p.Name, Width = p.Width, Height = p.Height, FlowText = p.FlowText, Tags = p.Tags, Template = p.Template,
        PdfBackground = p.PdfBackground,
        Layers = p.Layers.Select(l => new NoteLayer { Id = l.Id, Name = l.Name, IsVisible = l.IsVisible, IsLocked = l.IsLocked, Elements = l.Elements }).ToList(),
    };

    // ------------------------------------------------------------------ pens and erasers (S4.6a)
    /// <summary>Adds one stroke (test_notes ExportInk: the drawn bounds as the box, RGB colour, opacity at least 0.05,
    /// the stroke's own timing as replay metadata). Null when the page is full (DocumentValidator's limit).</summary>
    public InkElement? AddStroke(int page, StrokeInput input)
    {
        if (input.Samples.Count == 0 || Elements(page).Count >= DocumentValidator.MaxElementsPerLayer) return null;
        var box = InkOutline.Bounds(input.Samples, input.Style, input.Thickness);
        var ink = new InkElement
        {
            X = box.X, Y = box.Y, Width = box.Width, Height = box.Height,
            Color = input.Color.ToUpperInvariant(), Thickness = input.Thickness, PenStyle = input.Style,
            Opacity = Math.Max(.05, Math.Round(input.Opacity * 255) / 255.0),
            Samples = input.Samples.Select(s => new InkSample { X = s.X, Y = s.Y, Pressure = s.Pressure }).ToList(),
            Replay = new InkReplayMetadata { StartedUtc = input.StartedUtc, DurationMilliseconds = Math.Clamp(input.DurationMilliseconds, 1, 600000) },
            // S4.6c: test_notes InkSurface_StrokeCollected marks a stroke on a PDF page ("highlighter" or "ink")
            PdfAnnotation = PdfAnnotationService.ForPage(_pages[page], input.Style == "highlighter" ? "highlighter" : "ink"),
        };
        Record(page);
        SetElements(page, [.. Elements(page), Anchored(_pages[page], ink)]);
        return ink;
    }

    /// <summary>A drag (整筆擦除, moving, resizing, rotating) is one undo step, made when it first changes something.</summary>
    public void BeginGesture(int page)
    {
        _gesture = Capture(page);
        _gesturePushed = false;
        _gestureRedo = null;
    }

    /// <summary>Ends the drag (an untouched drag leaves no undo step).</summary>
    public void EndGesture()
    {
        _gesture = null;
        _gestureRedo = null;
    }

    /// <summary>Esc during a drag: the page goes back to how it was when the drag began, no undo step stays and the
    /// redo steps are back (test_notes CancelInkGesture records nothing).</summary>
    public void CancelGesture()
    {
        if (_gesture is not null && _gesturePushed && _undo.Count > 0 && ReferenceEquals(_undo.Peek(), _gesture))
        {
            _undo.Pop();
            _pages = _gesture.Pages;
            _anchors = _gesture.Anchors;
            if (_gestureRedo is not null) _redo = _gestureRedo;
        }
        EndGesture();
    }

    /// <summary>Removes every stroke the eraser touches at (x, y). Returns how many.</summary>
    public int EraseWholeAt(int page, double x, double y, double diameter)
    {
        var hit = Ink(page).Where(i => InkOutline.Hits(i, x, y, diameter)).ToHashSet();
        if (hit.Count == 0) return 0;
        Record(page);
        SetElements(page, Elements(page).Where(e => !(e is InkElement i && hit.Contains(i))).ToList());
        return hit.Count;
    }

    /// <summary>局部擦除 when the drag ends (test_notes FinishPointErase: computed first, so a failure leaves the page
    /// as it was). Returns null when it worked (or nothing was touched), else the text key of the reason.</summary>
    public string? ErasePartial(int page, IReadOnlyList<InkSample> path, double diameter)
    {
        if (path.Count == 0) return null;
        var replacement = new List<NoteElement>();
        bool changed = false;
        try
        {
            foreach (var item in Elements(page))
            {
                if (item is not InkElement ink) { replacement.Add(item); continue; }
                var parts = InkEditingOperations.EraseAlongPath(ink, path, Math.Clamp(diameter, 5, 50));
                if (parts.Count != 1 || !ReferenceEquals(parts[0], ink)) changed = true;
                replacement.AddRange(parts);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException) { return "ink.erase.failed"; }
        if (!changed) return null;
        if (replacement.Count > DocumentValidator.MaxElementsPerLayer) return "ink.erase.too_many";
        Record(page);
        SetElements(page, replacement);
        return null;
    }

    // ------------------------------------------------------------------ undo
    /// <summary>Undo: returns the page to show (the one the change was on), or -1.</summary>
    public int Undo() => Swap(_undo, _redo);

    public int Redo() => Swap(_redo, _undo);

    private int Swap(Stack<State> from, Stack<State> to)
    {
        if (from.Count == 0) return -1;
        var step = from.Pop();
        to.Push(new State(_pages, _anchors, step.Focus, step.FocusIndex));
        _pages = step.Pages;
        _anchors = step.Anchors;
        _dirty = true;
        int at = step.Focus == Guid.Empty ? -1 : IndexOf(step.Focus);
        return at >= 0 ? at : Math.Clamp(step.FocusIndex, 0, _pages.Count - 1);
    }

    // ------------------------------------------------------------------ saving
    /// <summary>The note differs from the file (what leaving and closing Leaf ask about).</summary>
    public bool HasChanges
    {
        get
        {
            if (_pages.Count != _original.Count || !SameAnchors(_anchors, _originalAnchors)) return true;
            for (int i = 0; i < _pages.Count; i++)
            {
                var a = _pages[i]; var b = _original[i];
                if (ReferenceEquals(a, b)) continue;
                if (a.Id != b.Id || a.Name != b.Name || a.FlowText != b.FlowText || !SameJson(a.Template, b.Template)) return true;
                var x = a.Layers[0].Elements; var y = b.Layers[0].Elements;
                if (ReferenceEquals(x, y)) continue;
                if (x.Count != y.Count || !x.Zip(y).All(z => Same(z.First, z.Second))) return true;
            }
            return false;
        }
    }

    private static bool SameAnchors(List<TextAudioAnchor>? a, List<TextAudioAnchor>? b) => ReferenceEquals(a, b) || SameJson(a, b);

    private static bool SameJson<T>(T a, T b) => ReferenceEquals(a, b) || System.Text.Json.JsonSerializer.Serialize(a) == System.Text.Json.JsonSerializer.Serialize(b);

    private static bool Same(NoteElement a, NoteElement b) =>
        ReferenceEquals(a, b) || a.Id == b.Id && System.Text.Json.JsonSerializer.Serialize(a) == System.Text.Json.JsonSerializer.Serialize(b);

    /// <summary>What <see cref="NotePageWriter"/> saves, or null when nothing differs from the file. The lists are
    /// copies and the pages are never changed, so the save can run off the UI thread.</summary>
    public NotePagesEdit? Edits() => HasChanges ? new NotePagesEdit([.. _pages], _anchors is null ? null : [.. _anchors], UsedNewAssets(), [.. _recorded]) : null;

    /// <summary>Saves (D209 A). On success the session continues from the saved file.</summary>
    public NoteWriteResult Save(RestorePointStore store) => Save(store, Edits());

    /// <summary>Saves an edit taken earlier with <see cref="Edits"/>, so this can run off the UI thread.</summary>
    public NoteWriteResult Save(RestorePointStore store, NotePagesEdit? edit) => NotePageWriter.Save(store, Entry, Snapshot, edit);

    /// <summary>After a save: the same note opened again from the file just written.</summary>
    public InkEditSession? Reopen(out string? unsupported) => Open(Entry with { Sha256 = SafeFiles.Sha256Hex(Entry.Path), ModifiedUtc = null }, out unsupported);

    // ------------------------------------------------------------------ pages (S4.6b1; test_notes NotePageOperations)
    /// <summary>A document holding the page list being edited, for test_notes' NotePageOperations (it changes the
    /// list it is given, never the pages: Delete also drops the deleted page's anchors).</summary>
    private NoteDocument Working() => new() { Id = Document.Id, Pages = [.. _pages], TextAudioAnchors = _anchors is null ? null : [.. _anchors] };

    /// <summary>S4.6d1: the note as edited so far, for the timeline's read-only plans (shares the pages: do not change it).</summary>
    public NoteDocument CurrentDocument() => new() { Id = Document.Id, Title = Document.Title, Pages = [.. _pages], TextAudioAnchors = _anchors is null ? null : [.. _anchors] };

    private void Take(NoteDocument doc)
    {
        _pages = doc.Pages;
        _anchors = doc.TextAudioAnchors;
    }

    /// <summary>新增頁面 after <paramref name="page"/>: returns the new page's index, or -1 at the page limit.</summary>
    public int AddPage(int page)
    {
        if (_pages.Count >= DocumentValidator.MaxPages) return -1;
        var doc = Working();
        var added = NotePageOperations.AddAfter(doc, _pages[page].Id);
        Record(page);
        Take(doc);
        return IndexOf(added.Id);
    }

    /// <summary>複製頁面: a full copy right after it (new ids, its own groups). Returns the copy's index, or -1.</summary>
    public int DuplicatePage(int page)
    {
        if (_pages.Count >= DocumentValidator.MaxPages) return -1;
        var doc = Working();
        // NotePageOperations.DuplicateAfter copies the page through JSON: the source page object is only read
        var copy = NotePageOperations.DuplicateAfter(doc, _pages[page].Id);
        Record(page);
        Take(doc);
        return IndexOf(copy.Id);
    }

    /// <summary>刪除頁面 (at least one page stays). Returns the index to show next, or -1 when refused.</summary>
    public int DeletePage(int page)
    {
        if (_pages.Count < 2) return -1;
        var doc = Working();
        if (!NotePageOperations.Delete(doc, _pages[page].Id)) return -1;
        Record(page);
        Take(doc);
        return Math.Min(page, _pages.Count - 1);
    }

    // ------------------------------------------------------------------ recordings (S4.6d1)
    /// <summary>After a recording was published: its text captures become anchors in the note, one undo step
    /// (test_notes CommitPublishedTextCaptures with AudioTextCaptureJournal.CommitPublished: deleted text is skipped,
    /// a pair already linked is skipped). Returns how many were added.</summary>
    public int CommitTextCaptures(AudioTimelineRecording published, IReadOnlyList<PendingTextAudioCapture> captures)
    {
        ArgumentNullException.ThrowIfNull(published);
        if (published.DocumentId != Document.Id) throw new InvalidDataException("錄音與目前筆記不屬於同一份文件。");
        if (captures.Count == 0) return 0;
        var doc = new NoteDocument { Id = Document.Id, Title = Document.Title, Pages = [.. _pages], TextAudioAnchors = _anchors is null ? null : [.. _anchors] };
        int before = doc.TextAudioAnchors?.Count ?? 0;
        int added = AudioTextCaptureJournal.CommitPublished(doc, published, captures);
        if (added == 0) return 0;
        int focus = IndexOf(captures[0].PageId);
        Record(focus >= 0 ? focus : 0);
        _anchors = doc.TextAudioAnchors;
        _recorded.AddRange(doc.TextAudioAnchors!.Skip(before));
        return added;
    }

    /// <summary>The page has text–audio anchors or a PDF background (deleting it asks first; D209).</summary>
    public bool PageHasAnchorsOrPdf(int page) => _pages[page].PdfBackground is not null || _anchors?.Any(a => a.PageId == _pages[page].Id) == true;

    /// <summary>上移／下移 and drag reordering. Returns the page's new index (unchanged when it did not move).</summary>
    public int MovePage(int page, int destination)
    {
        if (destination < 0 || destination >= _pages.Count || destination == page) return page;
        var doc = Working();
        Guid id = _pages[page].Id;
        if (!NotePageOperations.MoveToIndex(doc, id, destination)) return page;
        Record(page);
        Take(doc);
        return IndexOf(id);
    }

    /// <summary>重新命名 (at most 80 characters, trimmed). False when unchanged or too long.</summary>
    public bool RenamePage(int page, string name)
    {
        name = (name ?? "").Trim();
        if (name.Length > 80 || name == _pages[page].Name) return false;
        var copy = CopyPage(_pages[page]);
        var doc = new NoteDocument { Pages = [copy] };
        NotePageOperations.Rename(doc, copy.Id, name);
        Record(page);
        _pages = new List<NotePage>(_pages) { [page] = copy };
        return true;
    }

    /// <summary>換紙張 (blank, lines, grid, dots: test_notes PageTemplateService). False when unchanged.</summary>
    public bool SetPaper(int page, string kind)
    {
        if (!PageTemplateService.Kinds.Contains(kind, StringComparer.Ordinal) || (_pages[page].Template?.Kind ?? "blank") == kind) return false;
        var copy = CopyPage(_pages[page]);
        PageTemplateService.Set(copy, kind == "blank" ? null : PageTemplateService.Create(kind));
        Record(page);
        _pages = new List<NotePage>(_pages) { [page] = copy };
        return true;
    }
}
