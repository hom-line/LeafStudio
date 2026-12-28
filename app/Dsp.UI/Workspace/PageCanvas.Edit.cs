using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia;
using Avalonia.Media;
using System.Text.Json.Nodes;
using System.Runtime.InteropServices;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SkiaSharp;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Shell.UI.Edit;

namespace DuplexScanPDF.Shell.UI.Workspace;

public partial class PageCanvas
{
    private BrushSettings? _brush;
    private StrokeRecorder? _activeStroke;
    private readonly Stopwatch _strokeClock = new();
    private string? _lastTextClick;
    private long _lastTextClickTime;
    private readonly Dictionary<string, (PageObject Object, double Width, double Height, List<PreparedPath> Paths)> _inkCache = new();
    // while a stroke is drawn: the page and its objects as one picture, so a pointer move redraws only the stroke
    private RenderTargetBitmap? _strokeLayer;
    private Rect _strokeLayerRect;
    private IPointer? _strokePointer;
    private readonly Dictionary<string, (PageObject Object, RawPixels Raw, Bitmap? Bitmap, Rect Place)> _mosaicCache = new();
    private readonly Dictionary<string, (PageObject Object, RawPixels Raw, Bitmap? Bitmap, Rect Place)> _textCache = new();

    public BrushSettings? Brush
    {
        get => _brush;
        set
        {
            _brush = value;
            _activeStroke = null;
            DropStrokeLayer();
            Cursor = value is null ? Cursor.Default : new Cursor(StandardCursorType.Cross);
            InvalidateVisual();
        }
    }

    public StrokeRecorder? ActiveStroke => _activeStroke;
    public (int Width, int Height) PictureSize => _pageBitmap is { } bitmap
        ? (bitmap.PixelSize.Width, bitmap.PixelSize.Height) : (850, 1100);

    public event Action<StrokeRecorder>? StrokeDrawn;
    public event Action? BrushCancelled;
    public event Action<string>? TextEditRequested;

    private double? PenPressure(PointerEventArgs e) => e.Pointer.Type == PointerType.Pen
        ? e.GetCurrentPoint(this).Properties.Pressure : null;

    private bool StartStroke(PointerPressedEventArgs e)
    {
        if (_brush is null) return false;
        var point = e.GetPosition(this);
        if (!PageRect.Contains(point) || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return true;
        var (x, y) = ToPage(point);
        _strokeClock.Restart();
        _activeStroke = new StrokeRecorder(x, y, 0, PageRect.Width, PageRect.Height,
            _brush.Mode == "straight", PenPressure(e));
        e.Pointer.Capture(this);
        _strokePointer = e.Pointer;
        BeginHoldGesture();
        MakeStrokeLayer();
        InvalidateVisual();
        return true;
    }

    private void MakeStrokeLayer()
    {
        DropStrokeLayer();
        var pr = PageRect;
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        int w = (int)Math.Ceiling(pr.Width * scale), h = (int)Math.Ceiling(pr.Height * scale);
        if (w <= 0 || h <= 0 || (long)w * h > 40_000_000) return;      // no picture: the full page is drawn instead
        var layer = new RenderTargetBitmap(new PixelSize(w, h), new Vector(96 * scale, 96 * scale));
        using (var dc = layer.CreateDrawingContext())
        using (dc.PushTransform(Matrix.CreateTranslation(-pr.X, -pr.Y)))
            DrawPageLayer(dc, pr);
        _strokeLayer = layer;
        _strokeLayerRect = pr;
    }

    private void DropStrokeLayer()
    {
        _strokeLayer?.Dispose();
        _strokeLayer = null;
    }

    private bool MoveStroke(PointerEventArgs e)
    {
        if (_activeStroke is null) return _brush is not null;
        var (x, y) = ToPage(e.GetPosition(this));
        bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        bool moved = _activeStroke.Move(x, y, _strokeClock.Elapsed.TotalMilliseconds, PenPressure(e), shift);
        if (moved) InvalidateVisual();
        FeedHold((Math.Clamp(x, 0, 1), Math.Clamp(y, 0, 1)), moved, shift);
        return true;
    }

    private bool FinishStroke(PointerReleasedEventArgs e)
    {
        if (_brush is null) return false;
        e.Pointer.Capture(null);
        _strokePointer = null;
        var stroke = _activeStroke;
        var hold = _activeHold;
        _activeStroke = null;
        EndHoldGesture();
        DropStrokeLayer();
        if (stroke is not null)
        {
            var (x, y) = ToPage(e.GetPosition(this));
            bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
            stroke.Move(x, y, _strokeClock.Elapsed.TotalMilliseconds, PenPressure(e), shift);
            // S4.14a: a stroke with a hold gesture goes to the view model's EndHold instead
            if (hold is not null && _holdReleased is not null) _holdReleased(stroke, hold, (Math.Clamp(x, 0, 1), Math.Clamp(y, 0, 1)), shift);
            else StrokeDrawn?.Invoke(stroke);
        }
        _strokeClock.Stop();
        InvalidateVisual();
        return true;
    }

    private bool CancelBrush(KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _brush is null) return false;
        if (_activeHold is { Candidate: not null } held)
        {
            // S4.14a: Esc while a smart preview shows drops this stroke only (Tk "Esc 取消此筆")
            held.Cancel();
            CancelActiveStroke();
            e.Handled = true;
            return true;
        }
        CancelActiveStroke();
        Brush = null;
        BrushCancelled?.Invoke();
        e.Handled = true;
        return true;
    }

    private void CheckTextDoubleClick(PointerPressedEventArgs e)
    {
        if (_brush is not null) return;
        var hit = HitTestObject(e.GetPosition(this));
        if (hit?.Kind != "text") { _lastTextClick = null; return; }
        // Text added at the page centre can overlap another text. Edit the earliest matching text first;
        // its selection remains stable even when a later text covers it.
        var point = e.GetPosition(this);
        hit = _objects.FirstOrDefault(o => o.Kind == "text" && o.PageUid == _page?.Uid &&
            Math.Abs(point.X - ToView(o.X, o.Y).X) <= o.W * PageRect.Width / 2 &&
            Math.Abs(point.Y - ToView(o.X, o.Y).Y) <= o.H * PageRect.Height / 2) ?? hit;
        long now = Stopwatch.GetTimestamp();
        if (_lastTextClick == hit.Id && Stopwatch.GetElapsedTime(_lastTextClickTime, now).TotalMilliseconds <= 600)
        {
            _lastTextClick = null;
            TextEditRequested?.Invoke(hit.Id);
        }
        else
        {
            _lastTextClick = hit.Id;
            _lastTextClickTime = now;
        }
    }

    private void DrawInkObject(DrawingContext dc, PageObject obj, Rect pr)
    {
        if (!_inkCache.TryGetValue(obj.Id, out var cached) || !ReferenceEquals(cached.Object, obj) ||
            cached.Width != pr.Width || cached.Height != pr.Height)
        {
            var ops = InkOps.For(obj, pr.Width, pr.Height);
            if (ops is null) return;
            var paths = new List<PreparedPath>(ops.Count);
            foreach (var node in ops)
                if (node is JsonObject jo && PreparePath(jo) is { } prepared) paths.Add(prepared);
            cached = (obj, pr.Width, pr.Height, paths);
            _inkCache[obj.Id] = cached;
        }
        using (dc.PushTransform(Matrix.CreateTranslation(pr.X, pr.Y)))
            foreach (var path in cached.Paths) dc.DrawGeometry(path.Fill, path.Pen, path.Geometry);
    }

    private void DrawTextObject(DrawingContext dc, PageObject obj, Rect pr)
    {
        if ((obj.Kind == "formula" || !TextOps.IsNative(obj)) && _pageRaw is { } raw)
        {
            if (_textCache.TryGetValue(obj.Id, out var cached) && ReferenceEquals(cached.Object, obj) &&
                ReferenceEquals(cached.Raw, raw) && cached.Bitmap is { } bitmap)
            {
                var place = new Rect(pr.X + cached.Place.X * pr.Width, pr.Y + cached.Place.Y * pr.Height,
                    cached.Place.Width * pr.Width, cached.Place.Height * pr.Height);
                dc.DrawImage(bitmap, new Rect(0, 0, bitmap.PixelSize.Width, bitmap.PixelSize.Height), place);
                return;
            }
            if (!_textCache.TryGetValue(obj.Id, out var pending) || !ReferenceEquals(pending.Object, obj) || !ReferenceEquals(pending.Raw, raw))
            {
                _textCache.Remove(obj.Id, out var previous);
                previous.Bitmap?.Dispose();
                _textCache[obj.Id] = (obj, raw, null, default);
                _ = Task.Run(() => BuildText(obj, raw)).ContinueWith(task => Dispatcher.UIThread.Post(() =>
                {
                    if (task.Status != TaskStatus.RanToCompletion || task.Result is not { } made) return;
                    if (!_textCache.TryGetValue(obj.Id, out var current) ||
                        !ReferenceEquals(current.Object, obj) || !ReferenceEquals(current.Raw, raw)) return;
                    var result = PagePixels.ToBitmap(made.Pixels);
                    _textCache[obj.Id] = (obj, raw, result, made.Place);
                    InvalidateVisual();
                }));
            }
        }
        var center = ToView(obj.X, obj.Y);
        var rect = new Rect(center.X - obj.W * pr.Width / 2, center.Y - obj.H * pr.Height / 2,
            obj.W * pr.Width, obj.H * pr.Height);
        using (dc.PushTransform(new RotateTransform(obj.Angle, center.X, center.Y).Value))
        {
            if (Color.TryParse(obj.Background, out var bg))
                dc.FillRectangle(new SolidColorBrush(bg, obj.Opacity / 100.0), rect);
            var color = Color.TryParse(obj.TextColor, out var parsed) ? parsed : Colors.Black;
            var typeface = new Typeface(obj.FontFamily);
            double size = Math.Max(6, obj.FontSize * Math.Min(pr.Width, pr.Height) / 650);
            var lines = (obj.Text ?? "").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                var formatted = new FormattedText(lines[i], System.Globalization.CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, typeface, size, new SolidColorBrush(color, obj.Opacity / 100.0));
                dc.DrawText(formatted, new Point(rect.X + rect.Width * .018, rect.Y + size * (i + .1)));
            }
        }
    }

    private static (RawPixels Pixels, Rect Place)? BuildText(PageObject obj, RawPixels raw)
    {
        var stamp = obj.Kind == "formula" ? FormulaOps.Stamp(obj, raw.Width, raw.Height) : TextOps.Stamp(obj, raw.Width, raw.Height);
        if (stamp is null) return null;
        var bytes = stamp.Bgra;
        Premultiply(bytes);
        return (new RawPixels(bytes, stamp.PixelWidth, stamp.PixelHeight),
            new Rect(stamp.X0 / raw.Width, stamp.Y0 / raw.Height,
                (stamp.X1 - stamp.X0) / raw.Width, (stamp.Y1 - stamp.Y0) / raw.Height));
    }

    private void DrawMosaicObject(DrawingContext dc, PageObject obj, Rect pr)
    {
        var raw = _pageRaw;
        if (raw is not null && _mosaicCache.TryGetValue(obj.Id, out var cached) &&
            ReferenceEquals(cached.Object, obj) && ReferenceEquals(cached.Raw, raw))
        {
            if (cached.Bitmap is not null)
            {
                var place = new Rect(pr.X + cached.Place.X * pr.Width, pr.Y + cached.Place.Y * pr.Height,
                    cached.Place.Width * pr.Width, cached.Place.Height * pr.Height);
                dc.DrawImage(cached.Bitmap, new Rect(0, 0, cached.Bitmap.PixelSize.Width, cached.Bitmap.PixelSize.Height), place);
                return;
            }
        }
        else if (raw is not null)
        {
            _mosaicCache.Remove(obj.Id, out var previous);
            previous.Bitmap?.Dispose();
            _mosaicCache[obj.Id] = (obj, raw, null, default);
            _ = Task.Run(() => BuildMosaic(obj, raw)).ContinueWith(task => Dispatcher.UIThread.Post(() =>
            {
                if (task.Status != TaskStatus.RanToCompletion || task.Result is not { } made) return;
                if (!_mosaicCache.TryGetValue(obj.Id, out var current) ||
                    !ReferenceEquals(current.Object, obj) || !ReferenceEquals(current.Raw, raw)) return;
                var bitmap = PagePixels.ToBitmap(made.Pixels);
                _mosaicCache[obj.Id] = (obj, raw, bitmap, made.Place);
                InvalidateVisual();
            }));
        }
        var c = ToView(obj.X, obj.Y);
        dc.FillRectangle(new SolidColorBrush(Color.FromArgb(100, 120, 120, 120)),
            new Rect(c.X - obj.W * pr.Width / 2, c.Y - obj.H * pr.Height / 2, obj.W * pr.Width, obj.H * pr.Height));
    }

    private static (RawPixels Pixels, Rect Place)? BuildMosaic(PageObject obj, RawPixels raw)
    {
        using var baseBitmap = new SKBitmap(new SKImageInfo(raw.Width, raw.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        Marshal.Copy(raw.Pixels, 0, baseBitmap.GetPixels(), raw.Pixels.Length);
        var patch = MosaicOps.Patch(obj, baseBitmap, raw.Width, raw.Height);
        if (patch is null) return null;
        var bytes = patch.Bgra;
        Premultiply(bytes);
        return (new RawPixels(bytes, patch.PixelWidth, patch.PixelHeight),
            new Rect(patch.X0 / raw.Width, patch.Y0 / raw.Height,
                (patch.X1 - patch.X0) / raw.Width, (patch.Y1 - patch.Y0) / raw.Height));
    }

    private static void Premultiply(byte[] bytes)
    {
        for (int i = 0; i < bytes.Length; i += 4)
        {
            int alpha = bytes[i + 3];
            bytes[i] = (byte)(bytes[i] * alpha / 255);
            bytes[i + 1] = (byte)(bytes[i + 1] * alpha / 255);
            bytes[i + 2] = (byte)(bytes[i + 2] * alpha / 255);
        }
    }

    /// <summary>Drops a stroke being drawn (nothing is added) and releases the pointer.</summary>
    private void CancelActiveStroke()
    {
        if (_strokePointer is { } pointer && ReferenceEquals(pointer.Captured, this)) pointer.Capture(null);
        _strokePointer = null;
        EndHoldGesture();
        if (_activeStroke is null && _strokeLayer is null) return;
        _activeStroke = null;
        DropStrokeLayer();
        InvalidateVisual();
    }

    /// <summary>Frees the cached ink, text and mosaic pictures of objects that are not on this page.</summary>
    private void DropEditCacheExcept(string? pageUid)
    {
        foreach (var id in _inkCache.Where(kv => kv.Value.Object.PageUid != pageUid).Select(kv => kv.Key).ToList()) _inkCache.Remove(id);
        foreach (var id in _mosaicCache.Where(kv => kv.Value.Object.PageUid != pageUid).Select(kv => kv.Key).ToList())
        {
            _mosaicCache[id].Bitmap?.Dispose();
            _mosaicCache.Remove(id);
        }
        foreach (var id in _textCache.Where(kv => kv.Value.Object.PageUid != pageUid).Select(kv => kv.Key).ToList())
        {
            _textCache[id].Bitmap?.Dispose();
            _textCache.Remove(id);
        }
    }

    private void ClearEditCache()
    {
        _inkCache.Clear();
        DropStrokeLayer();
        foreach (var value in _mosaicCache.Values) value.Bitmap?.Dispose();
        _mosaicCache.Clear();
        foreach (var value in _textCache.Values) value.Bitmap?.Dispose();
        _textCache.Clear();
    }

    private void DrawActiveStroke(DrawingContext dc, Rect pr)
    {
        if (_activeStroke is not { Samples.Count: > 0 } stroke || _brush is null) return;
        var color = Color.TryParse(_brush.Color, out var parsed) ? parsed : Colors.Black;
        // S4.14a: while a smart candidate shows, the drawn stroke is faint under it
        double faint = _activeHold?.Candidate is not null ? .3 : 1;
        var pen = new Pen(new SolidColorBrush(color, faint * _brush.Opacity / 100.0),
            Math.Max(.25, _brush.Width * Math.Min(pr.Width, pr.Height) / 650), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        var points = stroke.Samples;
        if (points.Count == 1)
        {
            dc.DrawEllipse(pen.Brush, null, ToView(points[0].X, points[0].Y), pen.Thickness / 2, pen.Thickness / 2);
            return;
        }
        // one path, so a see-through brush does not darken where the pieces meet
        var line = new StreamGeometry();
        using (var g = line.Open())
        {
            g.BeginFigure(ToView(points[0].X, points[0].Y), false);
            for (int i = 1; i < points.Count; i++) g.LineTo(ToView(points[i].X, points[i].Y));
            g.EndFigure(false);
        }
        dc.DrawGeometry(null, pen, line);
    }
}
