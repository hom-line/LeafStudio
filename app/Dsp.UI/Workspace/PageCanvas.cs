using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;

namespace DuplexScanPDF.Shell.UI.Workspace;

/// <summary>The current page, large, with its objects drawn on top exactly where the export puts them (same
/// geometry as ShapeOps / the picture rule of D73). Objects can be selected, moved, resized with eight handles,
/// turned with a ninth, and new shapes are made by dragging. The canvas never changes the document itself: it
/// raises <see cref="ObjectChanged"/> / <see cref="ShapeDrawn"/> when a gesture ENDS (one undo step per gesture).</summary>
public partial class PageCanvas : Control
{
    /// <summary>Longest side of the page picture and of picture objects on screen.</summary>
    private const int ViewSide = 1600;

    private readonly Func<IPdfEngine?> _engine;
    private readonly Func<AlgoHost?> _algo;

    private PageItem? _page;
    private IReadOnlyList<PageObject> _objects = [];
    private bool _pageShown;
    private Bitmap? _pageBitmap;
    private RawPixels? _pageRaw;
    private int _showVersion;

    private string? _selectedObjectId;
    private string? _pendingShape;

    // Gesture state
    private enum DragMode { None, DrawShape, Move, Resize, Turn }
    private DragMode _mode = DragMode.None;
    private Point _gestureStart;
    private Point _gestureCurrent;
    private int _resizeHandle = -1;
    private PageObject? _dragObjectOrig;
    private PageObject? _tempPreviewObject;

    private readonly Dictionary<string, Bitmap?> _pictureCache = new(StringComparer.OrdinalIgnoreCase);

    public PageCanvas(Func<IPdfEngine?> engine, Func<AlgoHost?> algo)
    {
        _engine = engine;
        _algo = algo;
        Focusable = true;
        ClipToBounds = true;
    }

    /// <summary>Shows a page (null: nothing) with these objects (only those of this page are drawn). The page
    /// picture is made in the background; <see cref="PageShown"/> is true once it is on screen.</summary>
    public void Show(PageItem? page, IReadOnlyList<PageObject> objects)
    {
        if (page?.Uid != _page?.Uid)
        {
            // another page: a stroke being drawn belongs to the old one (review), and the old page's edit
            // pictures are not needed any more
            CancelActiveStroke();
            DropEditCacheExcept(page?.Uid);
        }
        bool samePage = _page is not null && page is not null &&
                        _page.Path == page.Path && _page.PdfPage == page.PdfPage &&
                        _page.PageRotation == page.PageRotation && _page.MirrorH == page.MirrorH && _page.MirrorV == page.MirrorV;

        _objects = [.. objects];
        ReleasePatchPicturesExcept(page?.Uid);

        if (samePage)
        {
            _page = page;      // the same picture, but maybe another item (a reload or a copy): objects follow its uid
            InvalidateVisual();
            return;
        }

        _page = page;
        _pageShown = false;
        _pageBitmap?.Dispose();
        _pageBitmap = null;
        _pageRaw = null;

        if (_page is null)
        {
            InvalidateVisual();
            return;
        }

        int version = Interlocked.Increment(ref _showVersion);
        var targetPage = _page;
        Task.Run(() =>
        {
            RawPixels? raw = PagePixels.FromPage(targetPage, ViewSide, _engine, _algo);
            if (raw is null || _showVersion != version) return;

            Dispatcher.UIThread.Post(() =>
            {
                if (_showVersion != version) return;
                try
                {
                    var wb = PagePixels.ToBitmap(raw);
                    _pageBitmap = wb;
                    _pageRaw = raw;
                    _pageShown = true;
                    InvalidateVisual();
                }
                catch
                {
                    _pageShown = false;
                }
            });
        });

        InvalidateVisual();
    }

    public PageItem? Page => _page;
    public bool PageShown => _pageShown;

    /// <summary>The page picture's rectangle inside this control (empty before the page is shown).</summary>
    public Rect PageRect
    {
        get
        {
            if (!_pageShown || _pageBitmap is null) return default;
            if (Bounds.Width <= 24 || Bounds.Height <= 24) return default;

            double availW = Bounds.Width - 24;
            double availH = Bounds.Height - 24;
            double imgW = _pageBitmap.PixelSize.Width;
            double imgH = _pageBitmap.PixelSize.Height;

            if (imgW <= 0 || imgH <= 0) return default;

            double k = Math.Min(availW / imgW, availH / imgH);
            double w = imgW * k;
            double h = imgH * k;
            double x = (Bounds.Width - w) / 2.0;
            double y = (Bounds.Height - h) / 2.0;
            return new Rect(x, y, w, h);
        }
    }

    public string? SelectedObjectId => _selectedObjectId;

    public void SelectObject(string? id)
    {
        if (_selectedObjectId != id)
        {
            _selectedObjectId = id;
            InvalidateVisual();
        }
    }

    /// <summary>Raised when the user selects an object or clicks empty space (null).</summary>
    public event Action<string?>? SelectionChanged;

    /// <summary>The next drag on the page draws this shape (null: back to selecting). One shape, then selecting again.</summary>
    public void BeginShape(string? shape)
    {
        _pendingShape = shape;
    }

    public string? PendingShape => _pendingShape;

    /// <summary>A shape was dragged out: (shape, centre x, centre y, width, height) as fractions of the page.
    /// For a line or an arrow the drag's start and end are the two ends (<see cref="PageObject.Points"/>):
    /// (shape, x, y, w, h, points).</summary>
    public event Action<string, double, double, double, double, IReadOnlyList<ObjectPoint>?>? ShapeDrawn;

    /// <summary>A move, resize or turn ended: the object with its new place, size or angle.</summary>
    public event Action<PageObject>? ObjectChanged;

    /// <summary>Delete was pressed with an object selected: its id.</summary>
    public event Action<string>? DeleteRequested;

    /// <summary>A point of the page (fractions 0..1 of its width and height) in this control's coordinates.</summary>
    public Point ToView(double x, double y)
    {
        var r = PageRect;
        return new Point(r.X + x * r.Width, r.Y + y * r.Height);
    }

    /// <summary>The reverse of <see cref="ToView"/> (not clamped).</summary>
    public (double X, double Y) ToPage(Point view)
    {
        var r = PageRect;
        if (r.Width <= 0 || r.Height <= 0) return (0, 0);
        return ((view.X - r.X) / r.Width, (view.Y - r.Y) / r.Height);
    }

    /// <summary>Where a handle of the selected object is, in this control's coordinates. 0-7: the eight resize
    /// handles clockwise from the top-left corner (0 top-left, 1 top, 2 top-right, 3 right, 4 bottom-right,
    /// 5 bottom, 6 bottom-left, 7 left) of the object's own (turned) box; 8: the turn handle above the top edge.</summary>
    public Point HandlePoint(int handle)
    {
        var obj = GetSelectedObject();
        if (obj is null) return default;
        return ComputeHandlePoint(obj, handle);
    }

    private PageObject? GetSelectedObject()
    {
        if (_selectedObjectId is null || _page is null) return null;
        if (_tempPreviewObject is not null && _tempPreviewObject.Id == _selectedObjectId) return _tempPreviewObject;
        return _objects.FirstOrDefault(o => o.Id == _selectedObjectId && o.PageUid == _page.Uid);
    }

    private Point ComputeHandlePoint(PageObject o, int handle)
    {
        var pr = PageRect;
        var c = ToView(o.X, o.Y);
        double bw = o.W * pr.Width;
        double bh = o.H * pr.Height;

        Point local = handle switch
        {
            0 => new Point(-bw / 2.0, -bh / 2.0),
            1 => new Point(0, -bh / 2.0),
            2 => new Point(bw / 2.0, -bh / 2.0),
            3 => new Point(bw / 2.0, 0),
            4 => new Point(bw / 2.0, bh / 2.0),
            5 => new Point(0, bh / 2.0),
            6 => new Point(-bw / 2.0, bh / 2.0),
            7 => new Point(-bw / 2.0, 0),
            8 => new Point(0, -bh / 2.0 - 28.0),
            _ => new Point(0, 0),
        };

        double rad = o.Angle * Math.PI / 180.0;
        double cos = Math.Cos(rad), sin = Math.Sin(rad);
        double rx = local.X * cos - local.Y * sin;
        double ry = local.X * sin + local.Y * cos;
        return new Point(c.X + rx, c.Y + ry);
    }

    public override void Render(DrawingContext dc)
    {
        dc.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var pr = PageRect;
        if (pr.Width <= 0 || pr.Height <= 0) return;

        if (_activeStroke is not null && _strokeLayer is { } layer && _strokeLayerRect == pr)
        {
            // drawing a stroke: the page and its objects do not change, only the new stroke is drawn again
            dc.DrawImage(layer, new Rect(0, 0, layer.PixelSize.Width, layer.PixelSize.Height), pr);
            DrawActiveStroke(dc, pr);
            DrawHoldPreview(dc, pr);
            return;
        }
        DrawPageLayer(dc, pr);
        if (_page is null) return;

        DrawActiveStroke(dc, pr);
        DrawHoldPreview(dc, pr);

        // Draw selection and handles
        var selected = GetSelectedObject();
        if (selected is not null)
        {
            DrawSelectionHighlight(dc, selected, pr);
        }

        // Draw pending shape preview during dragging
        if (_mode == DragMode.DrawShape && _pendingShape is not null)
        {
            DrawPendingShapePreview(dc, pr);
        }
        DrawSmartOverlays(dc, pr);
    }

    /// <summary>The page picture and its objects (no selection, no stroke being drawn).</summary>
    private void DrawPageLayer(DrawingContext dc, Rect pr)
    {
        dc.FillRectangle(Brushes.White, pr);
        if (_pageBitmap is not null)
        {
            dc.DrawImage(_pageBitmap, new Rect(0, 0, _pageBitmap.PixelSize.Width, _pageBitmap.PixelSize.Height), pr);
        }
        dc.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(40, 0, 0, 0)), 1), pr);

        if (_page is null) return;

        bool pendingPatchPreview = true;
        foreach (var item in _objects)
        {
            if (item.PageUid != _page.Uid || !IncludePageObject(item)) continue;
            if (pendingPatchPreview && !item.IsPatch)
            {
                DrawPatchPreview(dc, pr);
                pendingPatchPreview = false;
            }
            var obj = item;
            if (_tempPreviewObject is not null && _tempPreviewObject.Id == obj.Id)
            {
                obj = _tempPreviewObject;
            }
            DrawObject(dc, obj, pr);
        }
        if (pendingPatchPreview) DrawPatchPreview(dc, pr);
        DrawTextPreview(dc, pr);
    }

    protected virtual bool IncludePageObject(PageObject obj) => true;
    protected virtual void DrawPatchPreview(DrawingContext dc, Rect page) { }
    protected virtual void DrawTextPreview(DrawingContext dc, Rect page) { }

    protected void DrawObject(DrawingContext dc, PageObject obj, Rect pr)
    {
        if (obj.Kind == "ink") DrawInkObject(dc, obj, pr);
        else if (obj.Kind is "text" or "formula") DrawTextObject(dc, obj, pr);
        else if (obj.Kind == "mosaic") DrawMosaicObject(dc, obj, pr);
        else if (obj.Kind == "image")
        {
            DrawImageObject(dc, obj, pr);
        }
        else
        {
            DrawShapeObject(dc, obj, pr);
        }
    }

    private void DrawShapeObject(DrawingContext dc, PageObject obj, Rect pr)
    {
        var ops = ShapeOps.For(obj, pr.Width, pr.Height);
        if (ops is null) return;

        foreach (var node in ops)
        {
            if (node is JsonObject jo && jo["Kind"]?.GetValue<string>() == "path")
            {
                DrawPathOperation(dc, jo, pr.TopLeft);
            }
        }
    }

    /// <summary>A path operation of the export plan as ready-made geometry (page-rectangle coordinates), so a page
    /// with many objects is not rebuilt from JSON on every frame.</summary>
    private sealed record PreparedPath(Geometry Geometry, IBrush? Fill, IPen? Pen);

    private static void DrawPathOperation(DrawingContext dc, JsonObject jo, Point offset)
    {
        if (PreparePath(jo) is not { } path) return;
        using (dc.PushTransform(Matrix.CreateTranslation(offset.X, offset.Y))) dc.DrawGeometry(path.Fill, path.Pen, path.Geometry);
    }

    private static PreparedPath? PreparePath(JsonObject jo)
    {
        if (jo["Points"] is not JsonArray pointsArray || pointsArray.Count < 2) return null;

        var geo = new StreamGeometry();
        bool closed = jo["Closed"]?.GetValue<bool>() ?? false;
        using (var g = geo.Open())
        {
            var p0 = (JsonArray)pointsArray[0]!;
            g.BeginFigure(new Point(p0[0]!.GetValue<double>(), p0[1]!.GetValue<double>()), closed);
            for (int i = 1; i < pointsArray.Count; i++)
            {
                var pt = (JsonArray)pointsArray[i]!;
                if (pt.Count == 2)
                    g.LineTo(new Point(pt[0]!.GetValue<double>(), pt[1]!.GetValue<double>()));
                else if (pt.Count == 6)
                    g.CubicBezierTo(
                        new Point(pt[0]!.GetValue<double>(), pt[1]!.GetValue<double>()),
                        new Point(pt[2]!.GetValue<double>(), pt[3]!.GetValue<double>()),
                        new Point(pt[4]!.GetValue<double>(), pt[5]!.GetValue<double>()));
            }
            g.EndFigure(closed);
        }

        IBrush? fillBrush = null;
        if (jo["Fill"] is JsonArray fa && fa.Count >= 4)
            fillBrush = new ImmutableSolidColorBrush(Rgba(fa));

        IPen? strokePen = null;
        if (jo["Stroke"] is JsonArray sa && sa.Count >= 4)
        {
            double lw = jo["LineWidth"]?.GetValue<double>() ?? 1.0;
            ImmutableDashStyle? dashStyle = null;
            if (jo["Dash"] is JsonArray da && da.Count == 2)
                dashStyle = new ImmutableDashStyle([da[0]!.GetValue<double>() / lw, da[1]!.GetValue<double>() / lw], 0);
            // PDF line cap / join: 0 butt / miter, 1 round, 2 square / bevel (as in the export)
            int cap = jo["Cap"]?.GetValue<int>() ?? 0, join = jo["Join"]?.GetValue<int>() ?? 0;
            strokePen = new ImmutablePen(new ImmutableSolidColorBrush(Rgba(sa)), lw, dashStyle,
                cap == 1 ? PenLineCap.Round : cap == 2 ? PenLineCap.Square : PenLineCap.Flat,
                join == 1 ? PenLineJoin.Round : join == 2 ? PenLineJoin.Bevel : PenLineJoin.Miter);
        }
        return new PreparedPath(geo, fillBrush, strokePen);
    }

    private static Color Rgba(JsonArray a) => Color.FromArgb(
        (byte)Math.Clamp(a[3]!.GetValue<double>() * 255.0, 0, 255),
        (byte)Math.Clamp(a[0]!.GetValue<double>() * 255.0, 0, 255),
        (byte)Math.Clamp(a[1]!.GetValue<double>() * 255.0, 0, 255),
        (byte)Math.Clamp(a[2]!.GetValue<double>() * 255.0, 0, 255));

    private void DrawImageObject(DrawingContext dc, PageObject obj, Rect pr)
    {
        var c = ToView(obj.X, obj.Y);
        double bw = obj.W * pr.Width;
        double bh = obj.H * pr.Height;
        if (bw <= 0 || bh <= 0) return;

        Bitmap? bmp = obj.IsPatch ? GetPatchPicture(obj.Path) : GetOrLoadPicture(obj.Path);
        if (obj.IsPatch && bmp is null) return;

        using (dc.PushTransform(new RotateTransform(obj.Angle, c.X, c.Y).Value))
        {
            var destRect = new Rect(c.X - bw / 2.0, c.Y - bh / 2.0, bw, bh);
            if (bmp is not null)
            {
                using (dc.PushOpacity(obj.Opacity / 100.0))
                {
                    dc.DrawImage(bmp, new Rect(0, 0, bmp.PixelSize.Width, bmp.PixelSize.Height), destRect);
                }
            }
            else
            {
                dc.FillRectangle(new SolidColorBrush(Color.FromArgb(30, 100, 100, 100)), destRect);
                dc.DrawRectangle(null, new Pen(Brushes.Gray, 1), destRect);
            }
        }
    }

    private Bitmap? GetOrLoadPicture(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (_pictureCache.TryGetValue(path, out var bmp)) return bmp;

        _pictureCache[path] = null;     // one load per path; a picture that cannot be read stays a grey box
        Task.Run(() =>
        {
            var raw = PagePixels.FromPicture(path, ViewSide, _algo);
            if (raw is null) return;
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    _pictureCache[path] = PagePixels.ToBitmap(raw);
                    InvalidateVisual();
                }
                catch
                {
                }
            });
        });

        return null;
    }

    private void DrawSelectionHighlight(DrawingContext dc, PageObject obj, Rect pr)
    {
        var c = ToView(obj.X, obj.Y);
        double bw = obj.W * pr.Width;
        double bh = obj.H * pr.Height;

        // Draw rotated bounding box
        using (dc.PushTransform(new RotateTransform(obj.Angle, c.X, c.Y).Value))
        {
            var rect = new Rect(c.X - bw / 2.0, c.Y - bh / 2.0, bw, bh);
            var pen = new Pen(new SolidColorBrush(Color.FromRgb(0x19, 0x76, 0xD2)), 1.5, new DashStyle(new double[] { 4, 3 }, 0));
            dc.DrawRectangle(null, pen, rect);

            // Turn stem line to handle 8
            var topMid = new Point(c.X, c.Y - bh / 2.0);
            var turnHandle = new Point(c.X, c.Y - bh / 2.0 - 28.0);
            dc.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(0x19, 0x76, 0xD2)), 1.5), topMid, turnHandle);
        }

        // Draw handles in world coordinates
        var handleBrush = Brushes.White;
        var handlePen = new Pen(new SolidColorBrush(Color.FromRgb(0x19, 0x76, 0xD2)), 1.5);
        for (int h = 0; h < 8; h++)
        {
            var p = ComputeHandlePoint(obj, h);
            dc.DrawEllipse(handleBrush, handlePen, p, 4, 4);
        }

        // Handle 8 (turn handle)
        var turnPt = ComputeHandlePoint(obj, 8);
        var turnBrush = new SolidColorBrush(Color.FromRgb(0x43, 0xA0, 0x47));
        dc.DrawEllipse(turnBrush, new Pen(Brushes.White, 1.5), turnPt, 5, 5);
    }

    private void DrawPendingShapePreview(DrawingContext dc, Rect pr)
    {
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(180, 0x19, 0x76, 0xD2)), 1.5, new DashStyle(new double[] { 3, 3 }, 0));
        if (_pendingShape is "line" or "arrow")
        {
            dc.DrawLine(pen, _gestureStart, _gestureCurrent);
        }
        else
        {
            double minX = Math.Min(_gestureStart.X, _gestureCurrent.X);
            double maxX = Math.Max(_gestureStart.X, _gestureCurrent.X);
            double minY = Math.Min(_gestureStart.Y, _gestureCurrent.Y);
            double maxY = Math.Max(_gestureStart.Y, _gestureCurrent.Y);
            dc.DrawRectangle(null, pen, new Rect(minX, minY, Math.Max(1, maxX - minX), Math.Max(1, maxY - minY)));
        }
    }

    private int HitTestHandle(Point p)
    {
        var sel = GetSelectedObject();
        if (sel is null) return -1;
        for (int h = 0; h <= 8; h++)
        {
            var hp = ComputeHandlePoint(sel, h);
            double dx = p.X - hp.X, dy = p.Y - hp.Y;
            if (dx * dx + dy * dy <= 12 * 12)
            {
                return h;
            }
        }
        return -1;
    }

    private PageObject? HitTestObject(Point p)
    {
        if (_page is null) return null;
        var pr = PageRect;
        var pageObjs = _objects.Where(o => o.PageUid == _page.Uid).ToList();
        for (int i = pageObjs.Count - 1; i >= 0; i--)
        {
            var obj = pageObjs[i];
            var c = ToView(obj.X, obj.Y);
            double bw = obj.W * pr.Width;
            double bh = obj.H * pr.Height;

            double rad = -obj.Angle * Math.PI / 180.0;
            double lx = (p.X - c.X) * Math.Cos(rad) - (p.Y - c.Y) * Math.Sin(rad);
            double ly = (p.X - c.X) * Math.Sin(rad) + (p.Y - c.Y) * Math.Cos(rad);
            if (Math.Abs(lx) <= bw / 2.0 && Math.Abs(ly) <= bh / 2.0)
            {
                return obj;
            }
        }
        return null;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (StartStroke(e)) return;
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) CheckTextDoubleClick(e);
        if (_page is null || PageRect.Width <= 0) return;

        var p = e.GetPosition(this);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (StartSmartSelection(e)) return;

        e.Pointer.Capture(this);
        _gestureStart = p;
        _gestureCurrent = p;

        if (_pendingShape is not null)
        {
            _mode = DragMode.DrawShape;
            return;
        }

        int handle = HitTestHandle(p);
        if (handle >= 0)
        {
            _dragObjectOrig = GetSelectedObject();
            if (handle == 8)
            {
                _mode = DragMode.Turn;
            }
            else
            {
                _mode = DragMode.Resize;
                _resizeHandle = handle;
            }
            return;
        }

        var hit = HitTestObject(p);
        if (hit is not null)
        {
            _mode = DragMode.Move;
            _dragObjectOrig = hit;
            if (_selectedObjectId != hit.Id)
            {
                _selectedObjectId = hit.Id;
                SelectionChanged?.Invoke(hit.Id);
                InvalidateVisual();
            }
        }
        else
        {
            _mode = DragMode.None;
            if (_selectedObjectId is not null)
            {
                _selectedObjectId = null;
                SelectionChanged?.Invoke(null);
                InvalidateVisual();
            }
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (MoveStroke(e)) return;
        if (MoveMarquee(e)) return;
        if (_mode == DragMode.None) return;

        _gestureCurrent = e.GetPosition(this);
        var pr = PageRect;

        if (_mode == DragMode.DrawShape)
        {
            InvalidateVisual();
        }
        else if (_mode == DragMode.Move && _dragObjectOrig is not null)
        {
            var (currX, currY) = ToPage(_gestureCurrent);
            var (startX, startY) = ToPage(_gestureStart);
            double dx = currX - startX, dy = currY - startY;
            _tempPreviewObject = _dragObjectOrig with { X = _dragObjectOrig.X + dx, Y = _dragObjectOrig.Y + dy };
            InvalidateVisual();
        }
        else if (_mode == DragMode.Turn && _dragObjectOrig is not null)
        {
            var c = ToView(_dragObjectOrig.X, _dragObjectOrig.Y);
            double dx = _gestureCurrent.X - c.X, dy = _gestureCurrent.Y - c.Y;
            double deg = Math.Atan2(dy, dx) * 180.0 / Math.PI + 90.0;
            int newAngle = (int)Math.Round(((deg % 360.0) + 360.0) % 360.0);
            _tempPreviewObject = _dragObjectOrig with { Angle = newAngle };
            InvalidateVisual();
        }
        else if (_mode == DragMode.Resize && _dragObjectOrig is not null && _resizeHandle >= 0)
        {
            _tempPreviewObject = CalculateResizedObject(_dragObjectOrig, _resizeHandle, _gestureCurrent, pr);
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (FinishStroke(e)) return;
        if (FinishMarquee(e)) return;
        e.Pointer.Capture(null);
        var pr = PageRect;
        var endPos = e.GetPosition(this);

        if (_mode == DragMode.DrawShape && _pendingShape is not null)
        {
            double dist = Math.Sqrt(Math.Pow(_gestureStart.X - endPos.X, 2) + Math.Pow(_gestureStart.Y - endPos.Y, 2));
            if (dist >= 4.0)
            {
                string shape = _pendingShape;
                if (shape is "line" or "arrow")
                {
                    var (x0, y0) = ToPage(_gestureStart);
                    var (x1, y1) = ToPage(endPos);
                    double minX = Math.Min(x0, x1), maxX = Math.Max(x0, x1);
                    double minY = Math.Min(y0, y1), maxY = Math.Max(y0, y1);
                    double w = Math.Max(0.01, maxX - minX);
                    double h = Math.Max(0.01, maxY - minY);
                    double cx = minX + w / 2.0, cy = minY + h / 2.0;
                    var p0 = new ObjectPoint((x0 - minX) / w, (y0 - minY) / h);
                    var p1 = new ObjectPoint((x1 - minX) / w, (y1 - minY) / h);
                    ShapeDrawn?.Invoke(shape, cx, cy, w, h, [p0, p1]);
                }
                else
                {
                    var (x0, y0) = ToPage(_gestureStart);
                    var (x1, y1) = ToPage(endPos);
                    double minX = Math.Min(x0, x1), maxX = Math.Max(x0, x1);
                    double minY = Math.Min(y0, y1), maxY = Math.Max(y0, y1);
                    double w = Math.Max(0.01, maxX - minX);
                    double h = Math.Max(0.01, maxY - minY);
                    double cx = minX + w / 2.0, cy = minY + h / 2.0;
                    ShapeDrawn?.Invoke(shape, cx, cy, w, h, null);
                }
            }
            _pendingShape = null;
        }
        else if (_mode == DragMode.Move && _dragObjectOrig is not null)
        {
            var (currX, currY) = ToPage(endPos);
            var (startX, startY) = ToPage(_gestureStart);
            double dx = currX - startX, dy = currY - startY;
            if (Math.Abs(dx) > 0.0001 || Math.Abs(dy) > 0.0001)
            {
                var changed = _dragObjectOrig with { X = _dragObjectOrig.X + dx, Y = _dragObjectOrig.Y + dy };
                ObjectChanged?.Invoke(changed);
            }
        }
        else if (_mode == DragMode.Turn && _dragObjectOrig is not null)
        {
            var c = ToView(_dragObjectOrig.X, _dragObjectOrig.Y);
            double dx = endPos.X - c.X, dy = endPos.Y - c.Y;
            double deg = Math.Atan2(dy, dx) * 180.0 / Math.PI + 90.0;
            int newAngle = (int)Math.Round(((deg % 360.0) + 360.0) % 360.0);
            if (newAngle != _dragObjectOrig.Angle)
            {
                var changed = _dragObjectOrig with { Angle = newAngle };
                ObjectChanged?.Invoke(changed);
            }
        }
        else if (_mode == DragMode.Resize && _dragObjectOrig is not null && _resizeHandle >= 0)
        {
            var changed = CalculateResizedObject(_dragObjectOrig, _resizeHandle, endPos, pr);
            ObjectChanged?.Invoke(changed);
        }

        _mode = DragMode.None;
        _tempPreviewObject = null;
        _dragObjectOrig = null;
        _resizeHandle = -1;
        InvalidateVisual();
    }

    private PageObject CalculateResizedObject(PageObject o, int handle, Point pos, Rect pr)
    {
        var origCenter = ToView(o.X, o.Y);
        double bw = o.W * pr.Width;
        double bh = o.H * pr.Height;

        Point fixedLocal = handle switch
        {
            0 => new Point(bw / 2.0, bh / 2.0),
            1 => new Point(0, bh / 2.0),
            2 => new Point(-bw / 2.0, bh / 2.0),
            3 => new Point(-bw / 2.0, 0),
            4 => new Point(-bw / 2.0, -bh / 2.0),
            5 => new Point(0, -bh / 2.0),
            6 => new Point(bw / 2.0, -bh / 2.0),
            7 => new Point(bw / 2.0, 0),
            _ => new Point(0, 0),
        };

        double rad = o.Angle * Math.PI / 180.0;
        double cos = Math.Cos(rad), sin = Math.Sin(rad);
        var fixedView = origCenter + new Point(fixedLocal.X * cos - fixedLocal.Y * sin, fixedLocal.X * sin + fixedLocal.Y * cos);

        double invCos = Math.Cos(-rad), invSin = Math.Sin(-rad);
        double deltaX = (pos.X - fixedView.X) * invCos - (pos.Y - fixedView.Y) * invSin;
        double deltaY = (pos.X - fixedView.X) * invSin + (pos.Y - fixedView.Y) * invCos;

        double newBw = bw, newBh = bh;
        Point newCenterRel = new(0, 0);

        switch (handle)
        {
            case 0:
                newBw = Math.Max(5.0, -deltaX);
                newBh = Math.Max(5.0, -deltaY);
                newCenterRel = new Point(-newBw / 2.0, -newBh / 2.0);
                break;
            case 1:
                newBh = Math.Max(5.0, -deltaY);
                newCenterRel = new Point(0, -newBh / 2.0);
                break;
            case 2:
                newBw = Math.Max(5.0, deltaX);
                newBh = Math.Max(5.0, -deltaY);
                newCenterRel = new Point(newBw / 2.0, -newBh / 2.0);
                break;
            case 3:
                newBw = Math.Max(5.0, deltaX);
                newCenterRel = new Point(newBw / 2.0, 0);
                break;
            case 4:
                newBw = Math.Max(5.0, deltaX);
                newBh = Math.Max(5.0, deltaY);
                newCenterRel = new Point(newBw / 2.0, newBh / 2.0);
                break;
            case 5:
                newBh = Math.Max(5.0, deltaY);
                newCenterRel = new Point(0, newBh / 2.0);
                break;
            case 6:
                newBw = Math.Max(5.0, -deltaX);
                newBh = Math.Max(5.0, deltaY);
                newCenterRel = new Point(-newBw / 2.0, newBh / 2.0);
                break;
            case 7:
                newBw = Math.Max(5.0, -deltaX);
                newCenterRel = new Point(-newBw / 2.0, 0);
                break;
        }

        var newCenterView = fixedView + new Point(newCenterRel.X * cos - newCenterRel.Y * sin, newCenterRel.X * sin + newCenterRel.Y * cos);
        var (newPageX, newPageY) = ToPage(newCenterView);
        double newPageW = newBw / pr.Width;
        double newPageH = newBh / pr.Height;

        return o with { X = newPageX, Y = newPageY, W = newPageW, H = newPageH };
    }

    /// <summary>The canvas is rebuilt with its page (language change): free the pictures it made.</summary>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Interlocked.Increment(ref _showVersion);
        foreach (var bmp in _pictureCache.Values) bmp?.Dispose();
        _pictureCache.Clear();
        ReleasePatchPicturesExcept(null);
        _pageBitmap?.Dispose();
        _pageBitmap = null;
        _pageRaw = null;
        _pageShown = false;
        _page = null;
        CancelActiveStroke();
        ClearEditCache();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (CancelBrush(e)) return;
        if (e.Key == Key.Delete && _selectedObjectId is not null)
        {
            DeleteRequested?.Invoke(_selectedObjectId);
            e.Handled = true;
        }
    }
}
