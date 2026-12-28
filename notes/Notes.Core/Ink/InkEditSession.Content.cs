using System.Security.Cryptography;
using DuplexScanPDF.Notes.Edit;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.Ink;

/// <summary>S4.6b2 (D214 B, D215 A, D211 A): calibrated shapes and their handles, text boxes, page typing (FlowText)
/// and pictures, stored exactly as test_notes stores them (MainWindow InkSurface_StrokeCollected,
/// PrecisionHandle_DragDelta, LineEndpoint_DragDelta, ArrowWing_DragDelta, AddTextCore, InlineFlowEditor_TextChanged,
/// AddImage_Click).</summary>
public sealed partial class InkEditSession
{
    private readonly Dictionary<string, byte[]> _newAssets = new(StringComparer.Ordinal);

    // ------------------------------------------------------------------ calibrated shapes
    /// <summary>Adds the stroke as the shape previewed while the pen was held (test_notes InkSurface_StrokeCollected):
    /// the fitted points (pressure as WPF's float), <c>GeometryKind</c>, the drawn points kept in
    /// <c>OriginalSamples</c>, the stroke's own timing; the box is the shape's own outline (no curve fit). Null when
    /// the page is full.</summary>
    public InkElement? AddShape(int page, StrokeInput drawn, GeometryRecognition.Result fitted)
    {
        if (drawn.Samples.Count == 0 || fitted.Samples.Count == 0 || Elements(page).Count >= DocumentValidator.MaxElementsPerLayer) return null;
        var samples = fitted.Samples.Select(s => new InkSample { X = s.X, Y = s.Y, Pressure = (float)s.Pressure }).ToList();
        var box = InkOutline.Bounds(samples, drawn.Style, drawn.Thickness, shape: true);
        var ink = new InkElement
        {
            X = box.X, Y = box.Y, Width = box.Width, Height = box.Height,
            Color = drawn.Color.ToUpperInvariant(), Thickness = drawn.Thickness, PenStyle = drawn.Style,
            Opacity = Math.Max(.05, Math.Round(drawn.Opacity * 255) / 255.0),
            Samples = samples,
            GeometryKind = fitted.Kind,
            OriginalSamples = drawn.Samples.Select(s => new InkSample { X = s.X, Y = s.Y, Pressure = s.Pressure }).ToList(),
            Replay = new InkReplayMetadata { StartedUtc = drawn.StartedUtc, DurationMilliseconds = Math.Clamp(drawn.DurationMilliseconds, 1, 600000) },
            // S4.6c: the stroke's PDF mark, as InkSurface_StrokeCollected adds it before calibrating (a shape is never a
            // highlighter stroke)
            PdfAnnotation = PdfAnnotationService.ForPage(_pages[page], drawn.Style == "highlighter" ? "highlighter" : "ink"),
        };
        Record(page);
        SetElements(page, [.. Elements(page), Anchored(_pages[page], ink)]);
        return ink;
    }

    /// <summary>The precision handles of a calibrated triangle, rectangle, diamond or ellipse (test_notes
    /// GeometryPrecisionEditing.GetControls); empty for anything else.</summary>
    public static IReadOnlyList<GeometryPrecisionEditing.Control> Controls(InkElement ink)
    {
        if (ink.GeometryKind is not ("triangle" or "rectangle" or "diamond" or "ellipse")) return [];
        try { return GeometryPrecisionEditing.GetControls(ink); }
        catch (ArgumentException) { return []; }
    }

    /// <summary>The end handles of a calibrated line or arrow (start/tail, end/tip) and an arrow's two wings.</summary>
    public static (InkSample Start, InkSample End, InkSample? Wing1, InkSample? Wing2)? LineHandles(InkElement ink)
    {
        if (ink.GeometryKind == "line" && ink.Samples.Count >= 2) return (ink.Samples[0], ink.Samples[^1], null, null);
        if (ink.GeometryKind == "arrow" && ink.Samples.Count == 5) return (ink.Samples[0], ink.Samples[1], ink.Samples[2], ink.Samples[4]);
        return null;
    }

    /// <summary>Drags a precision handle to (x, y) inside a gesture (test_notes PrecisionHandle_DragDelta; Shift keeps
    /// the ratio). False when refused (off the page, degenerate) or nothing moved.</summary>
    public bool MoveControl(int page, Guid id, string key, double x, double y, bool keepRatio) =>
        ReplaceShape(page, id, s => GeometryPrecisionEditing.MoveControl(s, key, x, y, _pages[page].Width, _pages[page].Height, keepRatio));

    /// <summary>Drags a line's or an arrow's end (test_notes LineEndpoint_DragDelta: snaps to the axes unless Alt; an
    /// arrow also to the diagonals with Shift).</summary>
    public bool MoveLineEnd(int page, Guid id, bool start, double x, double y, bool snapAxis, bool snapDiagonal) =>
        ReplaceShape(page, id, s => s.GeometryKind == "arrow"
            ? InkEditingOperations.MoveArrowEndpoint(s, start, x, y, _pages[page].Width, _pages[page].Height, snapAxis, snapDiagonal)
            : InkEditingOperations.MoveLineEndpoint(s, start, x, y, _pages[page].Width, _pages[page].Height, snapAxis));

    /// <summary>Drags one arrow wing (1 or 2; test_notes ArrowWing_DragDelta).</summary>
    public bool MoveArrowWing(int page, Guid id, int wing, double x, double y) =>
        ReplaceShape(page, id, s => InkEditingOperations.MoveArrowWing(s, wing, x, y, _pages[page].Width, _pages[page].Height));

    /// <summary>test_notes ReplaceSelectedInk: no change (1e-7) leaves no undo step; the new stroke keeps only what
    /// test_notes' edit function copied (MoveControl drops replay and PDF data, line and arrow edits keep the PDF
    /// data), and its box is the drawn outline.</summary>
    private bool ReplaceShape(int page, Guid id, Func<InkElement, InkElement> edit)
    {
        int at = Elements(page).ToList().FindIndex(e => e.Id == id);
        if (at < 0 || Elements(page)[at] is not InkElement old || old.GeometryKind.Length == 0) return false;
        InkElement next;
        try { next = edit(old); }
        catch (ArgumentException) { return false; }
        if (old.Samples.Count == next.Samples.Count &&
            next.Samples.Select((p, i) => Math.Abs(p.X - old.Samples[i].X) < 1e-7 && Math.Abs(p.Y - old.Samples[i].Y) < 1e-7).All(b => b))
            return false;
        foreach (var s in next.Samples) s.Pressure = (float)s.Pressure;
        var box = InkOutline.Bounds(next.Samples, next.PenStyle, next.Thickness, shape: true);
        (next.X, next.Y, next.Width, next.Height) = box;
        Record(page);
        var list = Elements(page).ToList();
        list[at] = Anchored(_pages[page], next);
        SetElements(page, list);
        return true;
    }

    // ------------------------------------------------------------------ text boxes
    /// <summary>插入文字框 (test_notes AddTextCore): 「輸入文字…」 at (80, 100), 280 × 135, with the page's PDF data for
    /// text. Null when the page is full.</summary>
    public TextElement? AddTextBox(int page)
    {
        if (Elements(page).Count >= DocumentValidator.MaxElementsPerLayer) return null;
        var item = new TextElement
        {
            Text = "輸入文字…", X = 80, Y = 100, Width = 280, Height = 135,
            PdfAnnotation = PdfAnnotationService.ForPage(_pages[page], "text"),
        };
        Record(page);
        SetElements(page, [.. Elements(page), Anchored(_pages[page], item)]);
        return item;
    }

    /// <summary>Most characters in a text box (DocumentValidator).</summary>
    public const int MaxTextBoxChars = 1_000_000;

    /// <summary>The text box's new text (one undo step per editing session: the view wraps it in a gesture). False
    /// when unchanged, too long or not a text box.</summary>
    public bool SetText(int page, Guid id, string text)
    {
        if (text.Length > MaxTextBoxChars) return false;
        int at = Elements(page).ToList().FindIndex(e => e.Id == id);
        if (at < 0 || Elements(page)[at] is not TextElement old || old.Text == text) return false;
        var copy = (TextElement)NotePageWriter.CloneElement(old);
        copy.Text = text;
        Record(page);
        var list = Elements(page).ToList();
        list[at] = copy;
        SetElements(page, list);
        return true;
    }

    // ------------------------------------------------------------------ page typing (FlowText)
    /// <summary>The page's typed text as typed (test_notes InlineFlowEditor_TextChanged: line ends as "\n", empty is
    /// null). Returns "same", "saved" or "invalid" (over FlowTextService's limit: nothing changes, test_notes shows
    /// 「超出本頁文字限制，輸入未保存。」). The view groups typing into one undo step with <see cref="BeginGesture"/> and
    /// <see cref="EndTyping"/>.</summary>
    public string SetFlowText(int page, string text)
    {
        text = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
        if (string.Equals(_pages[page].FlowText ?? "", text, StringComparison.Ordinal)) return "same";
        try { FlowTextService.Validate(text); }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException) { return "invalid"; }
        var copy = CopyPage(_pages[page]);
        copy.FlowText = text.Length == 0 ? null : text;
        Record(page);
        _pages = new List<NotePage>(_pages) { [page] = copy };
        return "saved";
    }

    /// <summary>Ends a typing group (test_notes CommitPendingInlineFlowUndo): text typed and then taken back leaves
    /// no undo step, and the redo steps stay.</summary>
    public void EndTyping()
    {
        if (_gesture is not null && _gesturePushed && _undo.Count > 0 && ReferenceEquals(_undo.Peek(), _gesture))
        {
            int at = IndexOf(_gesture.Focus);
            var was = _gesture.Pages.FirstOrDefault(p => p.Id == _gesture.Focus);
            if (at >= 0 && was is not null && string.Equals(was.FlowText ?? "", _pages[at].FlowText ?? "", StringComparison.Ordinal))
            {
                _undo.Pop();
                if (_gestureRedo is not null) _redo = _gestureRedo;
            }
        }
        EndGesture();
    }

    // ------------------------------------------------------------------ pictures
    /// <summary>The width WPF decodes a picture at (test_notes DecodeImage: DecodePixelWidth 1200).</summary>
    public const int DecodeWidth = 1200;

    /// <summary>The height WPF's decoder gives a picture of <paramref name="pixelWidth"/> × <paramref name="pixelHeight"/>
    /// at width 1200 (measured with tools/s46_wpf_reference decode: the height scaled and rounded down, at least 1).</summary>
    public static int DecodedHeight(int pixelWidth, int pixelHeight) =>
        pixelWidth <= 0 || pixelHeight <= 0 ? 0 : (int)Math.Max(1, (long)pixelHeight * DecodeWidth / pixelWidth);

    /// <summary>插入圖片 (test_notes AddImage_Click) from a file's bytes, its extension and its pixel size (decoded by
    /// the view, which refuses a picture it cannot decode). The asset is named by the lowercase SHA-256 of the bytes;
    /// the picture is 440 wide at (80, 150), its height from the size WPF decodes it at. Returns the picture, or null
    /// and the reason: "size" (over 16 MiB), "format" (not PNG or JPEG), "pixels" (over 25,000,000 decoded pixels),
    /// "full" (the page is full).</summary>
    public ImageElement? AddPicture(int page, byte[] bytes, string extension, int pixelWidth, int pixelHeight, out string? refused)
    {
        refused = null;
        if (bytes.Length > NotePageWriter.MaxPictureBytes) { refused = "size"; return null; }
        string id = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        if (NotePageWriter.NewPicture(id, bytes) is { } why) { refused = why == "size" ? "size" : "format"; return null; }
        int height = DecodedHeight(pixelWidth, pixelHeight);
        if (height <= 0) { refused = "format"; return null; }
        if ((long)DecodeWidth * height > 25_000_000) { refused = "pixels"; return null; }
        if (Elements(page).Count >= DocumentValidator.MaxElementsPerLayer) { refused = "full"; return null; }
        double width = Math.Min(440, DecodeWidth);
        var img = new ImageElement
        {
            AssetId = id, MediaType = string.Equals(extension, ".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg",
            X = 80, Y = 150, Width = Math.Max(1, width), Height = Math.Max(1, width * height / DecodeWidth),
        };
        Record(page);
        if (!Snapshot.Assets.ContainsKey(id)) _newAssets[id] = bytes.ToArray();
        SetElements(page, [.. Elements(page), img]);
        return img;
    }

    /// <summary>A picture's bytes: from the note, or added in this session. Null when unknown.</summary>
    public byte[]? Asset(string id) =>
        Snapshot.Assets.TryGetValue(id, out var bytes) ? bytes : _newAssets.TryGetValue(id, out var fresh) ? fresh : null;

    /// <summary>S4.6c 匯出 PDF (test_notes CaptureCurrentPage, then _document and _assets): a detached copy of the note with
    /// its pages as they are now (unsaved changes included) and every asset of the note or added in this session.</summary>
    public (NoteDocument Document, IReadOnlyDictionary<string, byte[]> Assets) ExportCopy()
    {
        var doc = System.Text.Json.JsonSerializer.Deserialize<NoteDocument>(System.Text.Json.JsonSerializer.Serialize(Document))
                  ?? throw new InvalidDataException("Cannot clone the note for export.");
        doc.Pages = System.Text.Json.JsonSerializer.Deserialize<List<NotePage>>(System.Text.Json.JsonSerializer.Serialize(_pages)) ?? [];
        doc.TextAudioAnchors = _anchors is null ? null : System.Text.Json.JsonSerializer.Deserialize<List<TextAudioAnchor>>(System.Text.Json.JsonSerializer.Serialize(_anchors));
        var assets = new Dictionary<string, byte[]>(Snapshot.Assets, StringComparer.Ordinal);
        foreach (var (id, bytes) in _newAssets) assets.TryAdd(id, bytes);
        return (doc, assets);
    }

    /// <summary>The pictures added in this session that the pages still use (what the writer receives).</summary>
    private Dictionary<string, byte[]>? UsedNewAssets()
    {
        if (_newAssets.Count == 0) return null;
        var used = _pages.SelectMany(p => p.Layers).SelectMany(l => l.Elements).OfType<ImageElement>().Select(i => i.AssetId).ToHashSet(StringComparer.Ordinal);
        var kept = _newAssets.Where(kv => used.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        return kept.Count == 0 ? null : kept;
    }
}
