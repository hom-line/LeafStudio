using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using DuplexScanPDF.Notes.Ink;
using DuplexScanPDF.Notes.UI.Preview;
using DuplexScanPDF.Notes.UI.ViewModels;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.UI.Controls;

/// <summary>What drawing a page needs besides the page: words in the screen's language, decoded pictures, the audio
/// anchors of text boxes. The editor provides it; S4.6c 相容模式 draws pages through it too.</summary>
public interface IInkPageLook
{
    string Words(string key, params object?[] args);
    Bitmap? Picture(string assetId);
    IReadOnlyList<TextAudioAnchor>? Anchors { get; }
}

/// <summary>S4.6a + S4.6b1 + S4.6b2: one note page to write on, at the editor's zoom. Layers, as test_notes' PageSurface
/// stacks them: the paper (PageTemplateWpfRenderer), the PDF background, the page's typed text (FlowTextPreview), the
/// ink (highlighters under the other pens, like WPF), the text boxes and pictures (OverlayCanvas, drawn like
/// test_notes' editor boxes with their header bar), then the stroke being drawn, the shape preview and ghost, the
/// eraser circle and the selection (box, eight handles, rotation dot, alignment guides, shape handles). The saved ink
/// is redrawn only when it changes; the stroke being drawn is a separate layer, so writing stays quick on a full page.
/// Pen, mouse and touch all write; the pen's own eraser end erases whole strokes (WPF InkCanvas' inverted stylus).
/// With 統一框選 a drag outside the selection draws a selection rectangle, inside it moves the selection, on a handle
/// resizes it, on the dot above rotates it (Shift: 15° steps); Alt pauses snapping; Esc cancels the drag.
/// S4.6b2: holding the pen still for 650 ms previews the fitted shape (let go keeps it, Esc cancels); a calibrated
/// shape shows its own handles; clicking a text box with the pen (or double-clicking it) edits it on the page; 頁面打字
/// shows one editor over the paper.</summary>
public sealed class InkPageCanvas : Panel
{
    /// <summary>test_notes: the handles are 12 page units, the rotation dot 16, 32 above the box.</summary>
    public const double HandleSize = 12, RotateSize = 16, RotateGap = 32;

    /// <summary>test_notes' shape handles: line ends 14, arrow wings 12, precision points 13.</summary>
    public const double LineEndSize = 14, WingSize = 12, PrecisionSize = 13;

    /// <summary>test_notes CreateTextVisual / CreateImageVisual: the header bar is 25 high.</summary>
    public const double HeaderHeight = 25;

    public const string TextEditorName = "InkTextEditor", FlowEditorName = "InkFlowEditor";

    private enum Drag { None, Stroke, EraseWhole, ErasePoint, Box, Move, Resize, Rotate, Handle }

    internal static readonly FontFamily Font = new("Microsoft JhengHei UI, Microsoft JhengHei, PingFang TC, Noto Sans CJK TC, sans-serif");

    private readonly PageLayer _page;
    private readonly LiveLayer _live;
    private readonly TextBox _textEditor, _flowEditor;
    private InkEditorViewModel? _editor;
    private IPointer? _pointer;
    private readonly List<InkSample> _samples = [];
    private Drag _drag;
    private DateTimeOffset _started;
    private long _startTicks;
    private Point _from, _last;
    private ResizeAnchor _anchor;
    private SelectionTransform? _transform;
    private bool _moveStarted;
    private string _handle = "";
    private bool _loadingEditor;
    private long _lastPress;
    private Point _lastPressAt;

    // 長按圖形校準 (test_notes BeginGeometryGesture … GeometryHoldTimer_Tick)
    private readonly List<InkSample> _trace = [];
    private readonly UiTimer _holdTimer, _ghostTimer;
    private bool _tracking, _traceCancelled, _armed;
    private long _lastMotion;
    private GeometryRecognition.Result? _candidate;
    private List<InkSample>? _ghost;

    public InkPageCanvas()
    {
        Name = "InkPageCanvas";
        ClipToBounds = true;
        Background = Brushes.Transparent;
        Cursor = new Cursor(StandardCursorType.Cross);
        _page = new PageLayer(this);
        _live = new LiveLayer(this);
        _textEditor = MakeEditor(TextEditorName);
        _flowEditor = MakeEditor(FlowEditorName);
        _flowEditor.AcceptsTab = true;
        _flowEditor.Foreground = new SolidColorBrush(Color.FromRgb(0x26, 0x38, 0x4A));
        _flowEditor.CaretBrush = new SolidColorBrush(Color.FromRgb(0x19, 0x76, 0xD2));
        Children.Add(_page);
        Children.Add(_live);
        Children.Add(_textEditor);
        Children.Add(_flowEditor);
        // the editors draw no box of their own: the page layer draws test_notes' box under them
        Styles.Add(new Style(x => x.OfType<TextBox>().Class("inkEditor").Template().OfType<Border>().Name("PART_BorderElement"))
        {
            Setters =
            {
                new Setter(Border.BackgroundProperty, Brushes.Transparent), new Setter(Border.BorderBrushProperty, Brushes.Transparent),
                new Setter(Border.BorderThicknessProperty, new Thickness(0)),
            },
        });
        _textEditor.TextChanged += (_, _) =>
        {
            if (_loadingEditor || _editor is null) return;
            if (!_editor.EditText(_textEditor.Text ?? "")) LoadEditor(_textEditor, EditingText?.Text ?? "");
        };
        _textEditor.LostFocus += (_, _) => { if (!_loadingEditor) _editor?.EndTextEdit(); };
        _flowEditor.TextChanged += (_, _) =>
        {
            if (_loadingEditor || _editor is null) return;
            if (!_editor.TypeFlow(_flowEditor.Text ?? "")) LoadEditor(_flowEditor, _editor.CurrentPage?.FlowText ?? "");
        };
        _flowEditor.LostFocus += (_, _) => _editor?.CommitTyping();
        _holdTimer = new UiTimer(TimeSpan.FromMilliseconds(InkEditorViewModel.HoldTickMilliseconds), HoldTick);
        _ghostTimer = new UiTimer(TimeSpan.FromMilliseconds(InkEditorViewModel.GhostMilliseconds), ClearGhost);
    }

    private static TextBox MakeEditor(string name)
    {
        var box = new TextBox
        {
            Name = name, Classes = { "inkEditor" }, IsVisible = false, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            BorderThickness = new Thickness(0), MinHeight = 0, MinWidth = 0, FontFamily = Font, IsUndoEnabled = false,
            Background = Brushes.Transparent, VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Top,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(box, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        return box;
    }

    public InkEditorViewModel? Editor
    {
        get => _editor;
        set
        {
            if (_editor is not null) { _editor.PageChanged -= Redraw; _editor.PropertyChanged -= OnEditorProperty; _editor.TextEditStarted -= OnTextEditStarted; }
            _editor = value;
            if (_editor is not null) { _editor.PageChanged += Redraw; _editor.PropertyChanged += OnEditorProperty; _editor.TextEditStarted += OnTextEditStarted; }
            Redraw();
        }
    }

    private void OnEditorProperty(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName))
        {
            // Repaint localized headers, audio buttons and the shape preview without syncing editors.
            _page.InvalidateVisual();
            _live.InvalidateVisual();
        }
        else if (e.PropertyName is nameof(InkEditorViewModel.Zoom)) { InvalidateMeasure(); Redraw(); }
        else if (e.PropertyName is nameof(InkEditorViewModel.IsSelect) or nameof(InkEditorViewModel.IsTyping))
        {
            Cursor = new Cursor(_editor?.IsTyping == true ? StandardCursorType.Ibeam : _editor?.IsSelect == true ? StandardCursorType.Arrow : StandardCursorType.Cross);
            SyncEditors();
            if (_editor?.IsTyping == true) Dispatcher.UIThread.Post(() => _flowEditor.Focus());
        }
    }

    /// <summary>How many times the saved ink was drawn (tests: writing does not redraw it per move).</summary>
    public int PageRenders { get; private set; }

    /// <summary>The selection drag in progress (tests).</summary>
    public SelectionTransform? Transform => _transform;

    /// <summary>The shape previewed while holding (tests), or null.</summary>
    public GeometryRecognition.Result? ShapePreview => _armed ? _candidate : null;

    /// <summary>The ghost of the drawn stroke after a calibration (tests), or null.</summary>
    public IReadOnlyList<InkSample>? Ghost => _ghost;

    public TextBox TextEditor => _textEditor;
    public TextBox FlowEditor => _flowEditor;

    internal double Scale => _editor?.Zoom ?? 1;
    internal NotePage? Page => _editor?.CurrentPage;

    private void Redraw()
    {
        InvalidateMeasure();
        InvalidateArrange();
        _page.InvalidateVisual();
        _live.InvalidateVisual();
        SyncEditors();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var c in Children) c.Measure(availableSize);
        return Page is { } p ? new Size(p.Width * Scale, p.Height * Scale) : new Size(0, 0);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double s = Scale;
        foreach (var c in Children)
        {
            if (ReferenceEquals(c, _textEditor)) c.Arrange(TextEditorRect() is { } r ? new Rect(r.X * s, r.Y * s, r.Width * s, r.Height * s) : default);
            else if (ReferenceEquals(c, _flowEditor) && Page is { } p) c.Arrange(new Rect(50 * s, 50 * s, Math.Max(100, p.Width - 100) * s, Math.Max(100, p.Height - 100) * s));
            else c.Arrange(new Rect(finalSize));
        }
        return finalSize;
    }

    private Point PagePoint(Point p) => new(p.X / Scale, p.Y / Scale);

    // ------------------------------------------------------------------ editors on the page
    private TextElement? EditingText => _editor is { EditingText: Guid id, Session: { } session } ? session.Elements(_editor.PageIndex).OfType<TextElement>().FirstOrDefault(t => t.Id == id) : null;

    /// <summary>test_notes: the TextBox fills the box under the 25-high header, inside the 1-unit border.</summary>
    private Rect? TextEditorRect() => EditingText is { } t ? new Rect(t.X + 1, t.Y + 1 + HeaderHeight, Math.Max(1, t.Width - 2), Math.Max(1, t.Height - 2 - HeaderHeight)) : null;

    private void LoadEditor(TextBox box, string text)
    {
        if ((box.Text ?? "") == text) return;
        _loadingEditor = true;
        try { box.Text = text; }
        finally { _loadingEditor = false; }
    }

    /// <summary>Shows, hides and fills the editors (after page changes, undo, zoom, tool changes).</summary>
    private void SyncEditors()
    {
        double s = Scale;
        var editing = EditingText;
        _loadingEditor = true;
        try
        {
            _textEditor.IsVisible = editing is not null;
            if (editing is not null)
            {
                _textEditor.FontSize = Math.Clamp(editing.FontSize, 1, 400) * s;
                _textEditor.Padding = new Thickness(6 * s);
                _textEditor.Foreground = new SolidColorBrush(PagePreviewModel.ParseColor(editing.Color, Colors.Black));
                if ((_textEditor.Text ?? "") != editing.Text) _textEditor.Text = editing.Text;
            }
            bool typing = _editor?.IsTyping == true && Page is not null;
            _flowEditor.IsVisible = typing;
            if (typing)
            {
                _flowEditor.FontSize = 17 * s;
                _flowEditor.Padding = new Thickness(0);
                if ((_flowEditor.Text ?? "") != (Page!.FlowText ?? "")) _flowEditor.Text = Page.FlowText ?? "";
            }
        }
        finally { _loadingEditor = false; }
        InvalidateArrange();
    }

    private void OnTextEditStarted(bool selectAll)
    {
        SyncEditors();
        Dispatcher.UIThread.Post(() =>
        {
            if (!_textEditor.IsVisible) return;
            _textEditor.Focus();
            if (selectAll) _textEditor.SelectAll();
        });
    }

    // ------------------------------------------------------------------ selection geometry (page units)
    /// <summary>test_notes HandlePosition, kept on the page like ShowInkSelection does.</summary>
    public static Rect HandleRect(PageRect b, ResizeAnchor a, double pageW, double pageH)
    {
        (double x, double y) = a switch
        {
            ResizeAnchor.NW => (b.X, b.Y),
            ResizeAnchor.N => (b.CenterX, b.Y),
            ResizeAnchor.NE => (b.Right, b.Y),
            ResizeAnchor.E => (b.Right, b.CenterY),
            ResizeAnchor.SE => (b.Right, b.Bottom),
            ResizeAnchor.S => (b.CenterX, b.Bottom),
            ResizeAnchor.SW => (b.X, b.Bottom),
            _ => (b.X, b.CenterY),
        };
        return new Rect(Math.Clamp(x - HandleSize / 2, 0, Math.Max(0, pageW - HandleSize)), Math.Clamp(y - HandleSize / 2, 0, Math.Max(0, pageH - HandleSize)), HandleSize, HandleSize);
    }

    public static Rect RotateRect(PageRect b, double pageW, double pageH) =>
        new(Math.Clamp(b.CenterX - RotateSize / 2, 0, Math.Max(0, pageW - RotateSize)), Math.Clamp(b.Y - RotateGap, 0, Math.Max(0, pageH - RotateSize)), RotateSize, RotateSize);

    /// <summary>The selected shape's handles, top first (test_notes' z-order: wings, line ends, precision points),
    /// each as (key, rect, fill).</summary>
    public static IReadOnlyList<(string Key, Rect Rect, Color Fill)> ShapeHandles(InkElement? shape)
    {
        var list = new List<(string, Rect, Color)>();
        if (shape is null) return list;
        static Rect At(double x, double y, double size) => new(x - size / 2, y - size / 2, size, size);
        if (InkEditSession.LineHandles(shape) is { } line)
        {
            if (line.Wing1 is { } w1) list.Add(("wing1", At(w1.X, w1.Y, WingSize), Color.FromRgb(255, 240, 211)));
            if (line.Wing2 is { } w2) list.Add(("wing2", At(w2.X, w2.Y, WingSize), Color.FromRgb(255, 240, 211)));
            list.Add(("start", At(line.Start.X, line.Start.Y, LineEndSize), Colors.White));
            list.Add(("end", At(line.End.X, line.End.Y, LineEndSize), Colors.White));
        }
        foreach (var c in InkEditSession.Controls(shape)) list.Add((c.Key, At(c.X, c.Y, PrecisionSize), Color.FromRgb(231, 242, 255)));
        return list;
    }

    /// <summary>A calibrated triangle, rectangle, diamond or ellipse hides the eight resize handles (test_notes).</summary>
    private static bool PrecisionShown(InkElement? shape) => shape is not null && InkEditSession.Controls(shape).Count > 0;

    /// <summary>The selection box shown now (the drag's while dragging).</summary>
    private PageRect? ShownBounds => _transform?.Bounds ?? (_drag == Drag.Box ? null : _editor?.SelectionBounds);

    // ------------------------------------------------------------------ input
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_editor is not { IsReady: true, IsSaving: false } || _pointer is not null) return;
        var point = e.GetCurrentPoint(this);
        // S4.6d1: Ctrl + right-click on a stroke opens its recording (test_notes InkSurface_PreviewMouseDown)
        if (point.Properties.IsRightButtonPressed && (e.KeyModifiers & KeyModifiers.Control) != 0)
        {
            var hit = PagePoint(point.Position);
            _ = _editor.NavigateFromInkAsync(hit.X, hit.Y);
            e.Handled = true;
            return;
        }
        if (e.Pointer.Type == PointerType.Mouse && !point.Properties.IsLeftButtonPressed) return;
        // 筆跡跟著播放 shows the recording's ink: the page is not edited meanwhile
        if (_editor.IsReplaying) { e.Handled = true; return; }
        var at = PagePoint(point.Position);
        if (AudioButtonAt(at) is Guid withAudio)
        {
            _editor.NavigateFromText(withAudio);
            e.Handled = true;
            return;
        }
        // a second press within 500 ms and 4 units is a double-click (the first press's box drag can hide ClickCount)
        bool second = e.ClickCount >= 2 || (Stopwatch.GetElapsedTime(_lastPress).TotalMilliseconds < 500 && Math.Abs(at.X - _lastPressAt.X) + Math.Abs(at.Y - _lastPressAt.Y) < 4);
        _lastPress = Stopwatch.GetTimestamp();
        _lastPressAt = at;
        if (_editor.IsTyping) { _flowEditor.Focus(); e.Handled = true; return; }
        if (_editor.EditingText is not null) _editor.EndTextEdit();
        // test_notes: text boxes lie over the ink, so the pen clicks into them; 統一框選 edits one on a double-click
        if (!point.Properties.IsEraser && (_editor.IsPen || (_editor.IsSelect && second)) && _editor.TextAt(at.X, at.Y) is { } text)
        {
            _editor.BeginTextEdit(text.Id);
            e.Handled = true;
            return;
        }
        _drag = point.Properties.IsEraser || _editor.IsEraseWhole ? Drag.EraseWhole : _editor.IsErasePoint ? Drag.ErasePoint : _editor.IsSelect ? Drag.Box : Drag.Stroke;
        if (_drag == Drag.Box && !StartSelectionDrag(at)) { _drag = Drag.None; return; }
        _pointer = e.Pointer;
        _editor.GestureActive = true;
        e.Pointer.Capture(this);
        e.Handled = true;
        _samples.Clear();
        _from = _last = at;
        if (_drag == Drag.EraseWhole)
        {
            _editor.BeginErase();
            _editor.EraseWholeAt(at.X, at.Y);
        }
        _started = DateTimeOffset.UtcNow;
        _startTicks = Stopwatch.GetTimestamp();
        if (_drag is Drag.Stroke or Drag.ErasePoint or Drag.EraseWhole) _samples.Add(Sample(at, point, e.Pointer.Type));
        if (_drag == Drag.Stroke) BeginShapeTrace(at);
        _penTrace = _drag == Drag.Stroke && e.Pointer.Type == PointerType.Pen;
        if (_penTrace)
        {
            _editor.AudioTraceBegin();
            _editor.AudioTraceSample(at.X, at.Y, _samples[^1].Pressure);
        }
        _live.InvalidateVisual();
    }

    private bool _penTrace;

    /// <summary>S4.6d1: the 「▶ 音訊」 button of a text box with a recording time, under a page point.</summary>
    private Guid? AudioButtonAt(Point at)
    {
        if (_editor?.Session is not { } session || session.Anchors is not { Count: > 0 } anchors) return null;
        foreach (var t in session.Elements(_editor.PageIndex).OfType<TextElement>().Reverse())
        {
            if (!anchors.Any(a => a.TextItemId == t.Id && a.AnchorStatus == "active")) continue;
            var box = new Rect(t.X, t.Y, t.Width, t.Height);
            var local = at;
            if (t.RotationDegrees != 0 && Rotation(t.RotationDegrees, box).TryInvert(out var back)) local = at.Transform(back);
            var inner = box.Deflate(1);
            if (inner.Width <= 0 || inner.Height <= 0) continue;
            double bw = PageLayer.AudioButtonWidth(_editor);
            var button = new Rect(inner.Right - bw, inner.Y + (HeaderHeight - 22) / 2, bw, 22);
            if (button.Contains(local)) return t.Id;
        }
        return null;
    }

    /// <summary>test_notes: a shape handle drags that point, a handle resizes, the dot rotates, inside the box moves,
    /// elsewhere draws a new box.</summary>
    private bool StartSelectionDrag(Point at)
    {
        var editor = _editor!;
        var shape = editor.SelectedShape;
        foreach (var (key, rect, _) in ShapeHandles(shape))
        {
            if (!rect.Contains(at)) continue;
            editor.BeginShapeEdit();
            _drag = Drag.Handle;
            _handle = key;
            return true;
        }
        if (editor.SelectionBounds is { } b && Page is { } page)
        {
            if (!PrecisionShown(shape))
            {
                foreach (var a in Enum.GetValues<ResizeAnchor>())
                {
                    if (!HandleRect(b, a, page.Width, page.Height).Contains(at)) continue;
                    _transform = editor.BeginTransform();
                    if (_transform is null) return false;
                    _drag = Drag.Resize;
                    _anchor = a;
                    return true;
                }
            }
            if (RotateRect(b, page.Width, page.Height).Contains(at))
            {
                _transform = editor.BeginTransform();
                if (_transform is null) return false;
                editor.Session!.BeginRotate(_transform, at.X, at.Y);
                _drag = Drag.Rotate;
                return true;
            }
            if (b.Contains(at.X, at.Y))
            {
                _transform = editor.BeginTransform();
                if (_transform is null) return false;
                _drag = Drag.Move;
                _moveStarted = false;
                return true;
            }
        }
        editor.ClearSelection();
        _drag = Drag.Box;
        return true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var here = PagePoint(e.GetPosition(this));
        _live.Hover = _editor?.IsErasing == true || _drag == Drag.EraseWhole ? here : null;
        if (!ReferenceEquals(e.Pointer, _pointer) || _editor is null) { _live.InvalidateVisual(); return; }
        e.Handled = true;
        switch (_drag)
        {
            case Drag.Box:
                _last = here;
                break;
            case Drag.Move:
                MoveSelection(here, (e.KeyModifiers & KeyModifiers.Alt) == 0);
                break;
            case Drag.Resize when _transform is not null:
                if (_editor.Session!.Resize(_transform, _anchor, here.X - _last.X, here.Y - _last.Y)) _editor.TransformMoved();
                _last = here;
                break;
            case Drag.Rotate when _transform is not null:
                if (_editor.Session!.RotateTo(_transform, here.X, here.Y, (e.KeyModifiers & KeyModifiers.Shift) != 0)) _editor.TransformMoved();
                break;
            case Drag.Handle:
                _editor.MoveShapeHandle(_handle, here.X, here.Y, (e.KeyModifiers & KeyModifiers.Shift) != 0, (e.KeyModifiers & KeyModifiers.Alt) != 0);
                break;
            default:
                foreach (var point in e.GetIntermediatePoints(this))
                {
                    var at = PagePoint(point.Position);
                    if (_drag == Drag.EraseWhole) { _editor.EraseWholeAt(at.X, at.Y); continue; }
                    var last = _samples[^1];
                    if (_drag == Drag.ErasePoint)
                    {
                        // test_notes TrackPointErase: at most 500 points, one per page unit moved
                        if (_samples.Count < 500 && Math.Abs(at.X - last.X) + Math.Abs(at.Y - last.Y) >= 1) _samples.Add(new InkSample { X = at.X, Y = at.Y, Pressure = .5 });
                        continue;
                    }
                    SampleShapeTrace(at);
                    if (_penTrace) _editor.AudioTraceSample(at.X, at.Y, Math.Clamp(point.Properties.Pressure, 0, 1));
                    if (Math.Abs(at.X - last.X) + Math.Abs(at.Y - last.Y) < .25) continue;
                    _samples.Add(Sample(at, point, e.Pointer.Type));
                }
                break;
        }
        _live.InvalidateVisual();
    }

    /// <summary>test_notes: the move starts after 2 page units, then follows the pointer with SmartAlignment.</summary>
    private void MoveSelection(Point here, bool snap)
    {
        if (_transform is null || _editor?.Session is not { } session) return;
        double dx = here.X - _last.X, dy = here.Y - _last.Y;
        if (!_moveStarted && Math.Abs(dx) + Math.Abs(dy) < 2) return;
        _moveStarted = true;
        var r = session.Move(_transform, dx, dy, snap && _editor.Snap, 7 / Math.Max(0.45, Scale));
        if (r.EqualSpaceX || r.EqualSpaceY) _editor.ShowSnapHint(true);
        _last = here;
        _editor.TransformMoved();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!ReferenceEquals(e.Pointer, _pointer)) return;
        e.Handled = true;
        if (_drag == Drag.Box) _last = PagePoint(e.GetPosition(this));
        Finish(cancel: false);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (ReferenceEquals(e.Pointer, _pointer)) Finish(cancel: _drag is Drag.Move or Drag.Resize or Drag.Rotate or Drag.Handle);
    }

    /// <summary>Esc: a selection or precision-handle drag puts things back where they were; while holding a stroke,
    /// the shape preview is cancelled and the stroke stays freehand (test_notes Window_PreviewKeyDown).</summary>
    public bool CancelDrag()
    {
        if (_pointer is not null && _drag == Drag.Stroke && _tracking && !_traceCancelled)
        {
            _traceCancelled = true;
            _armed = false;
            _candidate = null;
            _editor?.ShapeCancelled();
            _live.InvalidateVisual();
            return true;
        }
        if (_pointer is null || _drag is not (Drag.Move or Drag.Resize or Drag.Rotate or Drag.Box or Drag.Handle)) return false;
        // test_notes cancels a precision drag; a line end or an arrow wing keeps what was dragged
        Finish(cancel: _drag != Drag.Handle || _handle is not ("start" or "end" or "wing1" or "wing2"));
        return true;
    }

    /// <summary>Ends the drag once (release, lost capture or cancel): the pointer is cleared before the capture is
    /// released, so the capture-lost event that follows finds nothing to finish.</summary>
    private void Finish(bool cancel)
    {
        var pointer = _pointer;
        if (pointer is null) return;
        _pointer = null;
        var editor = _editor;
        var samples = _samples.ToList();
        _samples.Clear();
        var drag = _drag;
        var transform = _transform;
        var shape = _armed && !_traceCancelled ? _candidate : null;
        var trace = samples;
        StopShapeTrace();
        _drag = Drag.None;
        _transform = null;
        _penTrace = false;
        pointer.Capture(null);
        if (editor is not null)
        {
            switch (drag)
            {
                case Drag.EraseWhole: editor.EndErase(); break;
                case Drag.ErasePoint: editor.ErasePartial(samples); break;
                case Drag.Stroke:
                    int ms = (int)Stopwatch.GetElapsedTime(_startTicks).TotalMilliseconds;
                    if (shape is not null && editor.AddShape(samples, _started, ms, shape)) ShowGhost(trace);
                    else editor.AddStroke(samples, _started, ms);
                    break;
                case Drag.Box when !cancel: editor.SelectIn(PageRect.FromPoints(_from.X, _from.Y, _last.X, _last.Y)); break;
                case Drag.Move or Drag.Resize or Drag.Rotate when transform is not null: editor.EndTransform(transform, cancel); break;
                case Drag.Handle: editor.EndShapeEdit(cancel); break;
            }
            editor.GestureActive = false;
        }
        Redraw();
    }

    /// <summary>The pen's pressure (0–1); the mouse and touch give 0.5, as WPF's mouse does.</summary>
    private static InkSample Sample(Point at, PointerPoint point, PointerType type) =>
        new() { X = at.X, Y = at.Y, Pressure = type == PointerType.Pen ? Math.Clamp(point.Properties.Pressure, 0, 1) : .5 };

    // ------------------------------------------------------------------ 長按圖形校準
    private void BeginShapeTrace(Point at)
    {
        StopShapeTrace();
        ClearGhost();
        if (_editor?.CanCalibrate != true) return;
        _tracking = true;
        _traceCancelled = false;
        _trace.Add(new InkSample { X = at.X, Y = at.Y, Pressure = .5 });
        _lastMotion = Stopwatch.GetTimestamp();
        _holdTimer.Start();
    }

    /// <summary>test_notes SampleGeometryGesture: off the page (beyond 3 units) is ignored, a move under 6 units is
    /// jitter and does not restart the hold, 100,000 points cancels.</summary>
    private void SampleShapeTrace(Point at)
    {
        if (!_tracking || _traceCancelled || Page is not { } page) return;
        if (at.X < -3 || at.Y < -3 || at.X > page.Width + 3 || at.Y > page.Height + 3) return;
        if (_trace.Count > 0)
        {
            var last = _trace[^1];
            if ((at.X - last.X) * (at.X - last.X) + (at.Y - last.Y) * (at.Y - last.Y) < 36) return;
        }
        if (_trace.Count >= 100000) { _traceCancelled = true; _armed = false; _candidate = null; return; }
        _trace.Add(new InkSample { X = at.X, Y = at.Y, Pressure = .5 });
        _lastMotion = Stopwatch.GetTimestamp();
        _armed = false;
        _candidate = null;
    }

    /// <summary>test_notes GeometryHoldTimer_Tick: after 650 ms without moving, fit and preview once.</summary>
    private void HoldTick()
    {
        if (!_tracking || _traceCancelled || _armed || _editor?.CanCalibrate != true) return;
        if (_pointer is null) { StopShapeTrace(); return; }
        if (Stopwatch.GetElapsedTime(_lastMotion).TotalMilliseconds < InkEditorViewModel.HoldMilliseconds) return;
        HoldNow();
    }

    /// <summary>The hold check itself (tests call it instead of waiting 650 ms).</summary>
    public bool HoldNow()
    {
        if (!_tracking || _traceCancelled || _armed || _editor is null) return false;
        var match = _editor.FitShape(_trace);
        if (match is null) return false;
        _candidate = match;
        _armed = true;
        _live.InvalidateVisual();
        return true;
    }

    private void StopShapeTrace()
    {
        _holdTimer.Stop();
        _tracking = false;
        _armed = false;
        _candidate = null;
        _trace.Clear();
    }

    private void ShowGhost(List<InkSample> original)
    {
        ClearGhost();
        _ghost = original;
        _ghostTimer.Start();
    }

    private void ClearGhost()
    {
        _ghostTimer.Stop();
        if (_ghost is null) return;
        _ghost = null;
        _live.InvalidateVisual();
    }

    // ------------------------------------------------------------------ drawing
    internal static Color Parse(string hex, double opacity)
    {
        var c = Color.TryParse(hex, out var parsed) ? parsed : Colors.Black;
        return Color.FromArgb((byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255), c.R, c.G, c.B);
    }

    internal static StreamGeometry Outline(IReadOnlyList<InkOutline.Pt> poly) => Outline([poly]);

    /// <summary>The stroke's pieces as one geometry, filled non-zero (a calibrated shape has one piece per segment).</summary>
    internal static StreamGeometry Outline(IReadOnlyList<IReadOnlyList<InkOutline.Pt>> pieces)
    {
        var g = new StreamGeometry();
        using var ctx = g.Open();
        ctx.SetFillRule(FillRule.NonZero);
        foreach (var poly in pieces)
        {
            if (poly.Count == 0) continue;
            ctx.BeginFigure(new Point(poly[0].X, poly[0].Y), true);
            for (int i = 1; i < poly.Count; i++) ctx.LineTo(new Point(poly[i].X, poly[i].Y));
            ctx.EndFigure(true);
        }
        return g;
    }

    private static Matrix ToMatrix(Affine a) => new(a.M11, a.M12, a.M21, a.M22, a.Dx, a.Dy);

    internal static Matrix Rotation(double degrees, Rect box)
    {
        if (degrees == 0) return Matrix.Identity;
        var c = box.Center;
        return Matrix.CreateTranslation(-c.X, -c.Y) * Matrix.CreateRotation(degrees * Math.PI / 180) * Matrix.CreateTranslation(c.X, c.Y);
    }

    private static FormattedText Line(string text, double size, IBrush brush) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(Font), size, brush);

    /// <summary>S4.6c 相容模式 (test_notes PdfCompatibilityPageRenderer): one page as the editor shows it when nothing is
    /// being edited — white, then the paper, the PDF picture, the typed text, the ink (highlighters first), the text
    /// boxes and pictures, every visible layer — scaled to <paramref name="pixelWidth"/> x <paramref name="pixelHeight"/>
    /// and clipped to the page. Returns the pixels as BGRA rows of pixelWidth * 4 bytes.</summary>
    public static byte[] RenderPage(NotePage page, Bitmap? pdf, IInkPageLook look, int pixelWidth, int pixelHeight)
    {
        using var bmp = new RenderTargetBitmap(new PixelSize(pixelWidth, pixelHeight), new Vector(96, 96));
        using (var dc = bmp.CreateDrawingContext())
        {
            dc.FillRectangle(Brushes.White, new Rect(0, 0, pixelWidth, pixelHeight));
            var rect = new Rect(0, 0, page.Width, page.Height);
            using (dc.PushTransform(Matrix.CreateScale(pixelWidth / page.Width, pixelHeight / page.Height)))
            using (dc.PushClip(rect))
            {
                PageLayer.Paper(dc, page, rect);
                if (pdf is not null) dc.DrawImage(pdf, rect);
                PageLayer.Flow(dc, page);
                var elements = page.Layers.Where(l => l.IsVisible).SelectMany(l => l.Elements).ToList();
                var ink = elements.OfType<InkElement>().ToList();
                foreach (var i in ink.Where(i => i.PenStyle == "highlighter").Concat(ink.Where(i => i.PenStyle != "highlighter")))
                    dc.DrawGeometry(new SolidColorBrush(Parse(i.Color, i.Opacity)), null, Outline(InkOutline.Pieces(i)));
                foreach (var e in elements)
                {
                    if (e is ImageElement img) PageLayer.Picture(dc, img, null, look);
                    else if (e is TextElement t) PageLayer.Text(dc, t, null, false, look);
                }
            }
        }
        byte[] pixels = new byte[pixelWidth * pixelHeight * 4];
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
        try { bmp.CopyPixels(new PixelRect(0, 0, pixelWidth, pixelHeight), handle.AddrOfPinnedObject(), pixels.Length, pixelWidth * 4); }
        finally { handle.Free(); }
        return pixels;
    }

    /// <summary>test_notes MakeDragHeader: 25 high, (237,245,255) with a (213,227,242) line under it, the label at 7,3
    /// in (31,92,153), 11 units.</summary>
    internal static void Header(DrawingContext dc, Rect bar, string label, double reserveRight = 0)
    {
        dc.FillRectangle(new SolidColorBrush(Color.FromRgb(237, 245, 255)), bar);
        dc.FillRectangle(new SolidColorBrush(Color.FromRgb(213, 227, 242)), new Rect(bar.X, bar.Bottom - 1, bar.Width, 1));
        using (dc.PushClip(new Rect(bar.X, bar.Y, Math.Max(0, bar.Width - reserveRight - 5), bar.Height)))
            dc.DrawText(Line(label, 11, new SolidColorBrush(Color.FromRgb(31, 92, 153))), new Point(bar.X + 7, bar.Y + 3));
    }

    /// <summary>The page: paper, PDF background, typed text, ink, text boxes and pictures.</summary>
    private sealed class PageLayer(InkPageCanvas owner) : Control
    {
        private readonly Dictionary<InkElement, (StreamGeometry Geometry, IBrush Brush)> _cache = new(ReferenceEqualityComparer.Instance);

        public override void Render(DrawingContext dc)
        {
            if (owner.Page is not { } page || owner._editor?.Session is not { } session) return;
            owner.PageRenders++;
            double s = owner.Scale;
            var rect = new Rect(0, 0, page.Width, page.Height);
            var moving = owner._transform;
            var movingInk = moving is null ? null : moving.InkIds.ToHashSet();
            using (dc.PushTransform(Matrix.CreateScale(s, s)))
            using (dc.PushClip(rect))
            {
                Paper(dc, page, rect);
                if (owner._editor.Background is { } bg && bg.PdfBitmap() is { } pdf) dc.DrawImage(pdf, rect);
                if (!owner._editor.IsTyping) Flow(dc, page);
                var elements = session.Elements(owner._editor.PageIndex);
                var ink = elements.OfType<InkElement>().ToList();
                if (owner._editor.ReplayFrame is { } frame)
                {
                    // 筆跡跟著播放 (test_notes LocalAudioSyncPlaybackWindow): only the recording's ink, each stroke up to
                    // the points written by the playing time
                    foreach (var r in frame)
                    {
                        var pts = r.Ink.Samples.Take(Math.Max(0, r.VisibleSamples)).ToList();
                        if (pts.Count == 0) continue;
                        dc.DrawGeometry(new SolidColorBrush(Parse(r.Ink.Color, r.Ink.Opacity)), null,
                            Outline(InkOutline.Pieces(pts, r.Ink.PenStyle, r.Ink.Thickness, r.Ink.GeometryKind.Length > 0)));
                    }
                    ink = [];
                }
                var live = new HashSet<InkElement>(ink, ReferenceEqualityComparer.Instance);
                foreach (var gone in _cache.Keys.Where(k => !live.Contains(k)).ToList()) _cache.Remove(gone);
                var matrix = moving is null ? Matrix.Identity : ToMatrix(moving.InkMatrix);
                foreach (var i in ink.Where(i => i.PenStyle == "highlighter").Concat(ink.Where(i => i.PenStyle != "highlighter")))
                {
                    if (!_cache.TryGetValue(i, out var drawn))
                        _cache[i] = drawn = (Outline(InkOutline.Pieces(i)), new SolidColorBrush(Parse(i.Color, i.Opacity)));
                    if (movingInk is not null && movingInk.Contains(i.Id))
                    {
                        using (dc.PushTransform(matrix)) dc.DrawGeometry(drawn.Brush, null, drawn.Geometry);
                    }
                    else dc.DrawGeometry(drawn.Brush, null, drawn.Geometry);
                }
                var editing = owner._editor.EditingText;
                foreach (var e in elements)
                {
                    SelectionTransform.OverlayBox? box = moving is not null && moving.Boxes.TryGetValue(e.Id, out var b) ? b : null;
                    if (e is ImageElement img) Picture(dc, img, box, owner._editor);
                    else if (e is TextElement t) Text(dc, t, box, t.Id == editing, owner._editor);
                }
            }
            dc.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(0x40, 0, 0, 0)), 1), new Rect(0, 0, page.Width * s, page.Height * s));
        }

        /// <summary>test_notes PageTemplateWpfRenderer.</summary>
        internal static void Paper(DrawingContext dc, NotePage page, Rect rect)
        {
            var template = page.Template;
            dc.FillRectangle(new SolidColorBrush(Parse(template?.BackgroundColor ?? "#FFFFFF", 1)), rect);
            if (template is null || template.Kind == "blank") return;
            try { PageTemplateService.Validate(template); }
            catch (InvalidDataException) { return; }
            var brush = new SolidColorBrush(Parse(template.PatternColor, 1));
            var pen = new Pen(brush, .8);
            foreach (var mark in PageTemplateService.Generate(page))
            {
                if (mark.IsDot) dc.DrawEllipse(brush, null, new Point(mark.X1, mark.Y1), 1.2, 1.2);
                else dc.DrawLine(pen, new Point(mark.X1, mark.Y1), new Point(mark.X2, mark.Y2));
            }
        }

        /// <summary>test_notes FlowTextPreview: at 50, 50, page width − 100 wide, at most page height − 100 high, 17
        /// units, #26384A, wrapping.</summary>
        internal static void Flow(DrawingContext dc, NotePage page)
        {
            if (string.IsNullOrEmpty(page.FlowText)) return;
            var ft = Line(page.FlowText, 17, new SolidColorBrush(Color.FromRgb(0x26, 0x38, 0x4A)));
            ft.MaxTextWidth = Math.Max(100, page.Width - 100);
            ft.MaxTextHeight = Math.Max(100, page.Height - 100);
            dc.DrawText(ft, new Point(50, 50));
        }

        /// <summary>test_notes CreateImageVisual: white, a 2-unit clear border, the header bar, the picture below it
        /// (Stretch.Uniform, centred).</summary>
        internal static void Picture(DrawingContext dc, ImageElement img, SelectionTransform.OverlayBox? moved, IInkPageLook look)
        {
            var box = moved is { } m ? new Rect(m.X, m.Y, m.Width, m.Height) : new Rect(img.X, img.Y, img.Width, img.Height);
            double rotation = moved?.Rotation ?? img.RotationDegrees;
            if (box.Width <= 0 || box.Height <= 0) return;
            using (dc.PushTransform(Rotation(rotation, box)))
            using (dc.PushClip(box))
            {
                dc.FillRectangle(Brushes.White, box);
                var inner = box.Deflate(2);
                if (inner.Width <= 0 || inner.Height <= 0) return;
                Header(dc, new Rect(inner.X, inner.Y, inner.Width, Math.Min(HeaderHeight, inner.Height)), look.Words("ink.picture.header"));
                var area = new Rect(inner.X, inner.Y + HeaderHeight, inner.Width, Math.Max(0, inner.Height - HeaderHeight));
                if (area.Height <= 0) return;
                if (look.Picture(img.AssetId) is { } bmp && bmp.Size.Width > 0 && bmp.Size.Height > 0)
                {
                    double k = Math.Min(area.Width / bmp.Size.Width, area.Height / bmp.Size.Height);
                    double w = bmp.Size.Width * k, h = bmp.Size.Height * k;
                    dc.DrawImage(bmp, new Rect(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h));
                }
                else dc.FillRectangle(Brushes.LightGray, area);
            }
        }

        internal static double AudioButtonWidth(IInkPageLook look) => Math.Max(55, Line(look.Words("ink.text.audio"), 10, Brushes.Gray).Width + 4 + 2);

        /// <summary>test_notes CreateTextVisual: a (205,219,234) 1-unit border, white unless it is a PDF note, the
        /// header bar (with 「▶ 音訊」 at its right), the text below with 6 units of padding, wrapping.</summary>
        internal static void Text(DrawingContext dc, TextElement t, SelectionTransform.OverlayBox? moved, bool editing, IInkPageLook look)
        {
            var box = moved is { } m ? new Rect(m.X, m.Y, m.Width, m.Height) : new Rect(t.X, t.Y, t.Width, t.Height);
            if (box.Width < 1 || box.Height < 1) return;
            double rotation = moved?.Rotation ?? t.RotationDegrees;
            var vm = look;
            using (dc.PushTransform(Rotation(rotation, box)))
            using (dc.PushClip(box))
            {
                if (t.PdfAnnotation is null) dc.FillRectangle(Brushes.White, box);
                var inner = box.Deflate(1);
                var anchor = vm.Anchors?.FirstOrDefault(a => a.TextItemId == t.Id && a.AnchorStatus == "active");
                string label = anchor is null ? vm.Words("ink.text.header")
                    : vm.Words("ink.text.header_audio", $"{Math.Max(0, anchor.MediaTimeMs) / 1000 / 60:D2}:{Math.Max(0, anchor.MediaTimeMs) / 1000 % 60:D2}");
                if (inner.Width > 0 && inner.Height > 0)
                {
                    var bar = new Rect(inner.X, inner.Y, inner.Width, Math.Min(HeaderHeight, inner.Height));
                    // the audio button: enabled when the box has a recording time (S4.6d1, test_notes)
                    var button = Line(vm.Words("ink.text.audio"), 10, new SolidColorBrush(anchor is null ? Color.FromRgb(0x83, 0x83, 0x83) : Color.FromRgb(0x1F, 0x5C, 0x99)));
                    double bw = AudioButtonWidth(vm);
                    Header(dc, bar, label, bw);
                    var br = new Rect(bar.Right - bw, bar.Y + (HeaderHeight - 22) / 2, bw, 22);
                    dc.DrawRectangle(new SolidColorBrush(anchor is null ? Color.FromRgb(0xF4, 0xF4, 0xF4) : Colors.White),
                        new Pen(new SolidColorBrush(anchor is null ? Color.FromRgb(0xAD, 0xB2, 0xB5) : Color.FromRgb(0x19, 0x76, 0xD2)), 1), br.Deflate(.5));
                    dc.DrawText(button, new Point(br.X + (br.Width - button.Width) / 2, br.Y + (br.Height - button.Height) / 2));
                    var body = new Rect(inner.X, inner.Y + HeaderHeight, inner.Width, Math.Max(0, inner.Height - HeaderHeight));
                    if (!editing && body.Height > 0 && !string.IsNullOrEmpty(t.Text))
                    {
                        using (dc.PushClip(body))
                        {
                            string text = t.Text.Length > 4000 ? t.Text[..4000] : t.Text;
                            var ft = Line(text, Math.Clamp(t.FontSize, 1, 400), new SolidColorBrush(PagePreviewModel.ParseColor(t.Color, Colors.Black)));
                            // WPF TextBox: padding 6, and its text view keeps 2 units on each side for the caret
                            ft.MaxTextWidth = Math.Max(1, body.Width - 12 - 4);
                            dc.DrawText(ft, new Point(body.X + 6 + 2, body.Y + 6));
                        }
                    }
                }
                dc.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromRgb(205, 219, 234)), 1), box.Deflate(.5));
            }
        }
    }

    /// <summary>The stroke being drawn, the shape preview and ghost, the 局部擦除 path, the eraser circle and the
    /// selection.</summary>
    private sealed class LiveLayer(InkPageCanvas owner) : Control
    {
        private static readonly IBrush Accent = new SolidColorBrush(Color.FromRgb(25, 118, 210));
        private static readonly IBrush Guide = new SolidColorBrush(Color.FromRgb(0xE5, 0x39, 0x35));

        public Point? Hover { get; set; }

        private static void Polyline(DrawingContext dc, IReadOnlyList<InkSample> points, IBrush brush, double width, bool dashed)
        {
            if (points.Count < 2) return;
            var pen = new Pen(brush, width, dashed ? new DashStyle([3, 3], 0) : null);
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(points[0].X, points[0].Y), false);
                for (int i = 1; i < points.Count; i++) ctx.LineTo(new Point(points[i].X, points[i].Y));
                ctx.EndFigure(false);
            }
            dc.DrawGeometry(null, pen, g);
        }

        public override void Render(DrawingContext dc)
        {
            if (owner._editor is not { } editor || owner.Page is not { } page) return;
            double s = owner.Scale;
            using (dc.PushTransform(Matrix.CreateScale(s, s)))
            {
                var samples = owner._samples;
                if (owner._pointer is not null && samples.Count > 0 && owner._drag is Drag.Stroke or Drag.ErasePoint)
                {
                    if (owner._drag == Drag.ErasePoint)
                    {
                        var pen = new Pen(new SolidColorBrush(Color.FromArgb(0x55, 0xE5, 0x39, 0x35)), editor.EraserSize, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
                        for (int i = 1; i < samples.Count; i++) dc.DrawLine(pen, new Point(samples[i - 1].X, samples[i - 1].Y), new Point(samples[i].X, samples[i].Y));
                    }
                    else
                    {
                        dc.DrawGeometry(new SolidColorBrush(Parse(editor.Color, editor.Opacity)), null,
                            Outline(InkOutline.Polygon(samples, editor.Style, editor.Width)));
                    }
                }
                // test_notes MakeGeometryPolyline: the ghost (gray, dashed, .48), the held trace (.37) and the fit (#1976D2, .95, 3)
                if (owner._ghost is { } ghost) Polyline(dc, ghost, new SolidColorBrush(Color.FromArgb((byte)Math.Round(.48 * 255), 128, 128, 128)), 2, true);
                if (owner.ShapePreview is { } fit)
                {
                    Polyline(dc, owner._trace, new SolidColorBrush(Color.FromArgb((byte)Math.Round(.37 * 255), 128, 128, 128)), 2, true);
                    Polyline(dc, fit.Samples, new SolidColorBrush(Color.FromArgb((byte)Math.Round(.95 * 255), 25, 118, 210)), 3, false);
                    var hint = Line(editor.ShapePreviewText(fit), 12, Accent);
                    double x = Math.Clamp(fit.Samples[0].X, 0, Math.Max(0, page.Width - 185)), y = Math.Clamp(fit.Samples[0].Y - 35, 0, Math.Max(0, page.Height - 26));
                    dc.FillRectangle(new SolidColorBrush(Color.FromArgb(230, 245, 250, 255)), new Rect(x, y, hint.Width + 12, hint.Height + 6));
                    dc.DrawText(hint, new Point(x + 6, y + 3));
                }
                // test_notes NavigateToLinkedObject: a dashed blue box for 1.4 s
                if (editor.Highlight is { } lit)
                    dc.DrawRectangle(null, new Pen(Accent, 2.5 / s, new DashStyle([4, 3], 0)), new Rect(lit.X, lit.Y, lit.Width, lit.Height));
                if (Hover is { } h && (editor.IsErasing || owner._drag == Drag.EraseWhole))
                    dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromRgb(0x58, 0x71, 0x8A)), 1 / s), h, editor.EraserSize / 2, editor.EraserSize / 2);
                if (owner._pointer is not null && owner._drag == Drag.Box)
                {
                    var r = PageRect.FromPoints(owner._from.X, owner._from.Y, owner._last.X, owner._last.Y);
                    dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x18, 25, 118, 210)), new Pen(Accent, 1 / s, new DashStyle([4, 3], 0)), new Rect(r.X, r.Y, r.Width, r.Height));
                }
                if (editor.IsSelect && owner.ShownBounds is { } b)
                {
                    var shape = editor.SelectedShape;
                    dc.DrawRectangle(null, new Pen(Accent, 1.2 / s, new DashStyle([4, 3], 0)), new Rect(b.X, b.Y, Math.Max(1, b.Width), Math.Max(1, b.Height)));
                    if (owner._drag is not Drag.Move)
                    {
                        if (!PrecisionShown(shape))
                            foreach (var a in Enum.GetValues<ResizeAnchor>())
                                dc.DrawRectangle(Brushes.White, new Pen(Accent, 1.2 / s), HandleRect(b, a, page.Width, page.Height));
                        var rot = RotateRect(b, page.Width, page.Height);
                        dc.DrawEllipse(Accent, null, rot.Center, RotateSize / 2, RotateSize / 2);
                        var handles = ShapeHandles(shape);
                        for (int i = handles.Count - 1; i >= 0; i--)
                            dc.DrawRectangle(new SolidColorBrush(handles[i].Fill), new Pen(Accent, 2), handles[i].Rect.Deflate(1));
                    }
                    if (owner._transform?.Snap is { } snap && owner._drag == Drag.Move)
                    {
                        var pen = new Pen(Guide, 1 / s, new DashStyle([3, 3], 0));
                        if (snap.GuideX is double gx) dc.DrawLine(pen, new Point(gx, 0), new Point(gx, page.Height));
                        if (snap.GuideY is double gy) dc.DrawLine(pen, new Point(0, gy), new Point(page.Width, gy));
                    }
                }
            }
        }
    }
}
