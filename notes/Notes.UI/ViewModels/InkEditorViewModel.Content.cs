using Avalonia.Media.Imaging;
using Avalonia.Threading;
using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.Ink;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.UI.ViewModels;

/// <summary>S4.6b2: 長按圖形校準 and the shape handles, 文字框 ＋, 頁面打字 and 圖片 ＋ (test_notes MainWindow).</summary>
public sealed partial class InkEditorViewModel
{
    /// <summary>test_notes GeometryModePicker (Tag; the name is the text key ink.shape.*).</summary>
    public static readonly IReadOnlyList<string> ShapeModes = ["auto", "line", "rectangle", "ellipse", "triangle", "diamond", "arrow"];

    /// <summary>test_notes: the hold that calibrates a shape, the jitter that does not count as moving, the ghost.</summary>
    public const int HoldMilliseconds = 650, HoldTickMilliseconds = 90, GhostMilliseconds = 1700, TypingGroupMilliseconds = 800;

    private bool _calibrate = true;
    private int _shapeMode;
    private Guid? _editingText;
    private Controls.UiTimer? _typingTimer;
    private bool _typingGroup;

    /// <summary>A text in the editor's language (the canvas draws the box headers with it).</summary>
    public string Words(string key, params object?[] args) => args.Length == 0 ? Tx(key) : Tx(key, args);

    // ------------------------------------------------------------------ 長按圖形校準
    /// <summary>長按圖形校準 (checked by default, as in test_notes).</summary>
    public bool Calibrate { get => _calibrate; set => Set(ref _calibrate, value); }

    public int ShapeModeIndex
    {
        get => _shapeMode;
        set { if (!_relabeling) Set(ref _shapeMode, Math.Clamp(value, 0, ShapeModes.Count - 1)); }
    }

    public IReadOnlyList<string> ShapeModeNames => ShapeModes.Select(k => Tx("ink.shape." + k)).ToList();

    /// <summary>A held stroke may be calibrated: the pen tool, 長按圖形校準 on, not the highlighter.</summary>
    public bool CanCalibrate => _calibrate && IsPen && _style != "highlighter" && IsReady;

    /// <summary>The hold ended (650 ms without moving): test_notes GeometryRecognition.TryFit on the traced points with
    /// the chosen mode. Null, and test_notes' 「未找到可靠形狀」 line, when nothing fits.</summary>
    public GeometryRecognition.Result? FitShape(IReadOnlyList<InkSample> trace)
    {
        GeometryRecognition.Result? match;
        try { match = GeometryRecognition.TryFit(trace, ShapeModes[_shapeMode]); }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException) { match = null; }
        if (match is null) SetMessage("ink.shape.none");
        return match;
    }

    /// <summary>The shape's name for the preview and the message (test_notes' hint, in the editor's language).</summary>
    public string ShapeHint(GeometryRecognition.Result match)
    {
        // GeometryRecognition adds " · 水平吸附" / " · 垂直吸附" to a line it snapped (end.Y = start.Y, or end.X = start.X)
        if (match.Kind == "line" && match.Hint.Contains(" · ", StringComparison.Ordinal) && match.Samples.Count >= 2)
            return Tx(match.Samples[0].Y == match.Samples[^1].Y ? "ink.shape.hint.line_h" : "ink.shape.hint.line_v");
        return Tx(ShapeModes.Contains(match.Kind) ? "ink.shape." + match.Kind : "ink.shape.auto");
    }

    /// <summary>The preview line (test_notes: hint + 「 · 放開確認 / Esc 取消」).</summary>
    public string ShapePreviewText(GeometryRecognition.Result match) => Tx("ink.shape.preview", ShapeHint(match));

    /// <summary>The held stroke was let go with a shape previewed: stored as the shape (test_notes StrokeCollected).</summary>
    public bool AddShape(IReadOnlyList<InkSample> samples, DateTimeOffset started, int durationMs, GeometryRecognition.Result match)
    {
        if (_session is null || samples.Count == 0) return false;
        var ink = _session.AddShape(_page, new StrokeInput(samples, _style, Color, Width, Opacity, started, durationMs), match);
        if (ink is null) SetMessage("ink.page_full");
        else SetMessage("ink.shape.done", ShapeHint(match));
        OfferStroke(ink);
        Changed();
        return ink is not null;
    }

    /// <summary>Esc while holding: the stroke stays freehand (test_notes 「幾何校準已取消，原始筆跡保留」).</summary>
    public void ShapeCancelled() => SetMessage("ink.shape.cancelled");

    // ------------------------------------------------------------------ shape handles
    /// <summary>The one selected calibrated shape, when exactly one stroke and nothing else is selected.</summary>
    public InkElement? SelectedShape =>
        _session is not null && IsSelect && _selection.Count == 1 && _session.Elements(_page).FirstOrDefault(e => e.Id == _selection[0]) is InkElement { GeometryKind.Length: > 0 } ink
            ? ink : null;

    /// <summary>A handle drag starts (one undo step when something changed).</summary>
    public void BeginShapeEdit() => _session?.BeginGesture(_page);

    /// <summary>Drags a handle: <paramref name="handle"/> is a precision key, "start"/"end" (a line's or arrow's ends) or
    /// "wing1"/"wing2". Shift keeps the ratio (and adds 45° snapping to an arrow), Alt pauses the axis snap.</summary>
    public bool MoveShapeHandle(string handle, double x, double y, bool shift, bool alt)
    {
        if (_session is null || SelectedShape is not { } shape) return false;
        bool moved = handle switch
        {
            "start" or "end" => _session.MoveLineEnd(_page, shape.Id, handle == "start", x, y, snapAxis: !alt, snapDiagonal: shift),
            "wing1" or "wing2" => _session.MoveArrowWing(_page, shape.Id, handle == "wing1" ? 1 : 2, x, y),
            _ => _session.MoveControl(_page, shape.Id, handle, x, y, keepRatio: shift),
        };
        if (moved) { Raise(nameof(SelectionBounds)); PageChanged?.Invoke(); }
        return moved;
    }

    /// <summary>The handle drag ended; Esc on a precision handle puts the shape back (test_notes).</summary>
    public void EndShapeEdit(bool cancel)
    {
        if (_session is null) return;
        if (cancel) _session.CancelGesture(); else _session.EndGesture();
        Changed();
    }

    // ------------------------------------------------------------------ text boxes
    /// <summary>The text box being edited on the page (the canvas shows its editor), or null.</summary>
    public Guid? EditingText => _editingText;

    /// <summary>文字框 ＋ (test_notes AddTextCore): a new box, edited at once with its text selected.</summary>
    private void AddTextBox()
    {
        if (_session is null) return;
        CommitTyping();
        EndTextEdit();
        var item = _session.AddTextBox(_page);
        if (item is null) { SetMessage("ink.sel.page_full"); return; }
        if (IsSelect || IsTyping) Tool = "pen";
        Changed();
        BeginTextEdit(item.Id, selectAll: true);
    }

    /// <summary>PDF 文字註記 (test_notes AddPdfText_Click): a text box, only on a PDF page; the session marks it as a PDF
    /// "text" annotation like every text box on a PDF page.</summary>
    private void AddPdfText()
    {
        if (CurrentPage?.PdfBackground is null) { SetMessage("ink.pdf.text.no_pdf"); return; }
        AddTextBox();
    }

    /// <summary>PDF 螢光筆 (test_notes AddPdfHighlighter_Click): the highlighter, shape fitting off (highlighting is never
    /// turned into a fitted shape), the pen tool.</summary>
    private void PdfHighlighter()
    {
        if (CurrentPage?.PdfBackground is null) { SetMessage("ink.pdf.highlighter.no_pdf"); return; }
        CommitTyping();
        EndTextEdit();
        Style = "highlighter";
        Calibrate = false;
        Tool = "pen";
        SetMessage("ink.pdf.highlighter.on");
    }

    /// <summary>Asks the canvas to select the new box's text (AddTextCore's SelectAll).</summary>
    public event Action<bool>? TextEditStarted;

    /// <summary>Double-click on a text box (or a new one): edit it on the page; the session is one undo step.</summary>
    public void BeginTextEdit(Guid id, bool selectAll = false)
    {
        if (_session is null || _session.Elements(_page).FirstOrDefault(e => e.Id == id) is not TextElement) return;
        EndTextEdit();
        _editingText = id;
        _session.BeginGesture(_page);
        Raise(nameof(EditingText));
        PageChanged?.Invoke();
        TextEditStarted?.Invoke(selectAll);
    }

    /// <summary>The text box editor's text changed. False when it was over DocumentValidator's 1,000,000 characters:
    /// nothing changes and the canvas puts the box's text back in the editor (test_notes would keep it on screen
    /// and then fail to save).</summary>
    public bool EditText(string text)
    {
        if (_session is null || _editingText is not Guid id) return true;
        if (text.Length > InkEditSession.MaxTextBoxChars) { SetMessage("ink.text.too_long"); return false; }
        if (_session.SetText(_page, id, text)) { Raise(nameof(Status)); Commands(); OfferText(id, text); }
        return true;
    }

    /// <summary>The editor lost focus (or Esc, another tool, undo, saving).</summary>
    public void EndTextEdit()
    {
        if (_editingText is null) return;
        _editingText = null;
        _session?.EndGesture();
        Raise(nameof(EditingText));
        Changed();
    }

    /// <summary>The text box at a page point (the top one), or null.</summary>
    public TextElement? TextAt(double x, double y)
    {
        if (_session is null) return null;
        foreach (var t in _session.Elements(_page).OfType<TextElement>().Reverse())
        {
            // undo the box's rotation about its centre
            double cx = t.X + t.Width / 2, cy = t.Y + t.Height / 2, a = -t.RotationDegrees * Math.PI / 180;
            double px = cx + (x - cx) * Math.Cos(a) - (y - cy) * Math.Sin(a), py = cy + (x - cx) * Math.Sin(a) + (y - cy) * Math.Cos(a);
            if (px >= t.X && px <= t.X + t.Width && py >= t.Y && py <= t.Y + t.Height) return t;
        }
        return null;
    }

    // ------------------------------------------------------------------ 頁面打字 (FlowText)
    public bool IsTyping => _tool == "type";

    /// <summary>The page editor's text changed (test_notes InlineFlowEditor_TextChanged). False when it was over the
    /// limit: the canvas puts the page's text back.</summary>
    public bool TypeFlow(string text)
    {
        if (_session is null || !IsTyping) return true;
        if (!_typingGroup) { _session.BeginGesture(_page); _typingGroup = true; }
        string r = _session.SetFlowText(_page, text);
        if (r == "invalid") { SetMessage("ink.type.invalid"); return false; }
        if (r == "saved")
        {
            Raise(nameof(Status)); Commands();
            _typingTimer ??= MakeTypingTimer();
            _typingTimer.Stop();
            _typingTimer.Start();
        }
        return true;
    }

    private Controls.UiTimer MakeTypingTimer() => new(TimeSpan.FromMilliseconds(TypingGroupMilliseconds), CommitTyping);

    /// <summary>Ends the typing group (800 ms without typing, leaving, undo, saving): text typed and taken back
    /// leaves no undo step (test_notes CommitPendingInlineFlowUndo).</summary>
    public void CommitTyping()
    {
        _typingTimer?.Stop();
        if (!_typingGroup) return;
        _typingGroup = false;
        _session?.EndTyping();
        Raise(nameof(Status)); Commands();
        RefreshPages();
    }

    // ------------------------------------------------------------------ 圖片 ＋
    /// <summary>The view's file picker (PNG / JPG); returns the chosen path or null.</summary>
    public Func<Task<string?>>? PickPicture { get; set; }

    private async Task AddPictureAsync()
    {
        if (PickPicture is null) return;
        string? path = await PickPicture();
        if (path is not null) await AddPictureFile(path);
    }

    /// <summary>Adds a picture from a file (test_notes AddImage_Click; the picker calls this, tests call it directly):
    /// over 16 MiB, not PNG or JPEG, unreadable or over 25,000,000 decoded pixels is refused with a message. The size
    /// is read from the header, so the picture is decoded once, for drawing (DecodeToWidth; a very large PNG still
    /// needs its full size in memory while it is decoded: S4.6b2 known issue).</summary>
    public async Task<bool> AddPictureFile(string path)
    {
        if (_session is null) return false;
        var session = _session;
        int page = _page;
        byte[] bytes;
        Bitmap? shown;
        int w, h;
        try
        {
            if (new FileInfo(path).Length > NotePageWriter.MaxPictureBytes) { SetMessage("ink.picture.failed", Tx("ink.picture.size")); return false; }
            (bytes, w, h, shown) = await Task.Run(() =>
            {
                byte[] data = File.ReadAllBytes(path);
                if (!PictureHeader.TrySize(data, out int pw, out int ph)) throw new NotSupportedException("no picture size");
                // the session refuses it anyway: no decoding
                if ((long)InkEditSession.DecodeWidth * InkEditSession.DecodedHeight(pw, ph) > 25_000_000) return (data, pw, ph, (Bitmap?)null);
                using var ms = new MemoryStream(data, writable: false);
                return (data, pw, ph, (Bitmap?)Bitmap.DecodeToWidth(ms, 880));
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            SetMessage("ink.picture.failed", Tx("ink.picture.format"));
            return false;
        }
        if (!ReferenceEquals(session, _session) || page != _page) { shown?.Dispose(); return false; }
        CommitTyping();
        EndTextEdit();
        var img = session.AddPicture(page, bytes, Path.GetExtension(path), w, h, out string? refused);
        if (img is null)
        {
            shown?.Dispose();
            SetMessage(refused == "full" ? "ink.sel.page_full" : "ink.picture.failed", Tx("ink.picture." + (refused ?? "format")));
            return false;
        }
        if (!_pictures.ContainsKey(img.AssetId)) _pictures[img.AssetId] = shown; else shown?.Dispose();
        Changed();
        return true;
    }
}
