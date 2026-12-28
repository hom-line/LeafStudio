using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using DuplexScanPDF.Shell.UI.Design;

namespace LeafStem.UI.Workbench;

/// <summary>S6.81 (P1 A): the pages of a PDF one after another, to scroll through. Only the pages in view and one on each side are
/// drawn, by the engine, in the background, nearest first; a page not drawn yet is an empty sheet of its size. At most
/// <see cref="Kept"/> drawn pages are kept. Ctrl+wheel zooms. Found text is framed (P2 A).</summary>
internal sealed class PdfPages : ScrollViewer
{
    public const string PagesName = "WorkbenchPdfPages";
    public const int Kept = 12;
    public const double Gap = 12, Least = 0.1, Most = 8;
    /// <summary>The most pixels of one drawn page (the engine's own limit is 16 million).</summary>
    public const long MostPixels = 12_000_000;

    private readonly Canvas _canvas = new();
    private readonly Dictionary<int, Border> _sheets = new();
    private readonly Dictionary<int, (Bitmap Bitmap, double Zoom)> _drawn = new();
    private readonly LinkedList<int> _used = new();
    private readonly List<Control> _marks = new();
    private IReadOnlyList<PdfSize> _sizes = [];
    private double[] _tops = [];
    private string? _path;
    private IPdfSource? _source;
    private double _zoom = 1;
    private int _serial, _current = -1;
    private Task _drawing = Task.CompletedTask;

    /// <summary>The page at the top third of the view changed (0-based).</summary>
    public event Action<int>? PageChanged;

    /// <summary>Zoom changed by Ctrl+wheel (the bar shows it).</summary>
    public event Action? Zoomed;

    /// <summary>The ScrollViewer's own look (a control of another type has none).</summary>
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    /// <summary>適合寬度 holds: the width is fitted again when the view's size changes (not after a zoom by hand).</summary>
    private bool _fitting;

    public PdfPages()
    {
        Name = PagesName;
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
        VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
        Content = _canvas;
        this[!BackgroundProperty] = Leaf.Res("Page");
        ScrollChanged += (_, _) => Look();
        SizeChanged += (_, _) =>
        {
            if (_fitting && Bounds.Width > 0 && _path is not null)
            {
                FitWidth();
                Zoomed?.Invoke();
            }
            Look();
        };
        AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) || _path is null) return;
            e.Handled = true;
            SetZoom(e.Delta.Y > 0 ? _zoom * 1.1 : _zoom / 1.1);
            Zoomed?.Invoke();
        }, RoutingStrategies.Tunnel);
    }

    // for the tests and the view
    public double Zoom => _zoom;
    public int Current => Math.Max(0, _current);
    public IReadOnlyCollection<int> Drawn => _drawn.Keys;
    public Task Drawing => _drawing;
    public int Marks => _marks.Count;
    internal IReadOnlyList<Control> MarkControls => _marks;
    internal double TopOf(int page) => page >= 0 && page < _tops.Length ? _tops[page] : 0;

    public void Show(string path, IPdfSource source, IReadOnlyList<PdfSize> sizes)
    {
        Clear();
        (_path, _source, _sizes) = (path, source, sizes);
        FitWidth();          // and again as its size changes, until zoomed by hand (manual check 12-23: it opened at 90%)
    }

    public void Clear()
    {
        _serial++;
        _path = null;
        _source = null;
        _sizes = [];
        _tops = [];
        _current = -1;
        _canvas.Children.Clear();
        _sheets.Clear();
        _marks.Clear();
        _marked = null;
        Failed.Clear();
        foreach (var (bitmap, _) in _drawn.Values) bitmap.Dispose();
        _drawn.Clear();
        _used.Clear();
    }

    public void FitWidth()
    {
        double widest = _sizes.Count == 0 ? 1 : _sizes.Max(s => s.Width);
        double room = (Bounds.Width > 0 ? Bounds.Width : 800) - 2 * Gap - 20;
        Apply(room / Math.Max(1, widest));
        _fitting = true;
    }

    public void FitPage()
    {
        if (_sizes.Count == 0) return;
        var page = _sizes[Current];
        double width = (Bounds.Width > 0 ? Bounds.Width : 800) - 2 * Gap - 20, height = (Bounds.Height > 0 ? Bounds.Height : 600) - 2 * Gap;
        SetZoom(Math.Min(width / Math.Max(1, page.Width), height / Math.Max(1, page.Height)));
    }

    /// <summary>A zoom asked for (放大, 縮小, Ctrl+wheel, 適合整頁): the width is no longer fitted by itself.</summary>
    public void SetZoom(double zoom)
    {
        _fitting = false;
        Apply(zoom);
    }

    private void Apply(double zoom)
    {
        if (Math.Abs(Math.Clamp(zoom, Least, Most) - _zoom) < 0.0005 && _tops.Length == _sizes.Count) return;          // the same: nothing moves
        int keep = Current;
        _zoom = Math.Clamp(zoom, Least, Most);
        Lay();
        GoTo(keep);
    }

    /// <summary>Scrolls so that the page's top is at the top of the view (a little space above it).</summary>
    public void GoTo(int page, double within = 0)
    {
        if (page < 0 || page >= _tops.Length) return;
        UpdateLayout();
        double y = _tops[page] + within * _sizes[page].Height * _zoom - (within > 0 ? Bounds.Height / 3 : Gap);
        Offset = new Vector(Offset.X, Math.Clamp(y, 0, Math.Max(0, Extent.Height - Viewport.Height)));
        bool told = _current == page;
        _current = page;          // the page asked for, even near the end where the view cannot scroll to its top
        Look(keep: true);
        if (!told) PageChanged?.Invoke(page);
    }

    /// <summary>Frames the boxes (parts of the page) on a page; none: the frames go.</summary>
    public void Mark(int page, IReadOnlyList<(double X, double Y, double W, double H)> boxes)
    {
        foreach (var c in _marks) _canvas.Children.Remove(c);
        _marks.Clear();
        _marked = null;
        if (page < 0 || page >= _tops.Length || boxes.Count == 0) return;
        var size = _sizes[page];
        double left = Left(page);
        foreach (var (x, y, w, h) in boxes)
        {
            var r = new Rectangle { Width = Math.Max(2, w * size.Width * _zoom + 4), Height = Math.Max(2, h * size.Height * _zoom + 4), StrokeThickness = 2, IsHitTestVisible = false };
            r[!Shape.StrokeProperty] = Leaf.Res("Accent");
            r[!Shape.FillProperty] = Leaf.Res("AccentSoft");
            r.Opacity = 0.6;
            Canvas.SetLeft(r, left + x * size.Width * _zoom - 2);
            Canvas.SetTop(r, _tops[page] + y * size.Height * _zoom - 2);
            _marks.Add(r);
            _canvas.Children.Add(r);
        }
        _marked = (page, boxes);
    }

    private (int Page, IReadOnlyList<(double X, double Y, double W, double H)> Boxes)? _marked;

    private double Left(int page) => Gap + Math.Max(0, (_canvas.Width - 2 * Gap - _sizes[page].Width * _zoom) / 2);

    /// <summary>Where each page is at this zoom; the sheets move, their pictures stay until drawn again.</summary>
    private void Lay()
    {
        _tops = new double[_sizes.Count];
        double y = Gap, widest = 0;
        for (int i = 0; i < _sizes.Count; i++)
        {
            _tops[i] = y;
            y += _sizes[i].Height * _zoom + Gap;
            widest = Math.Max(widest, _sizes[i].Width * _zoom);
        }
        _canvas.Width = Math.Max(widest + 2 * Gap, Bounds.Width > 0 ? Bounds.Width - 20 : 0);
        _canvas.Height = y;
        foreach (var (page, sheet) in _sheets) Place(page, sheet);
        if (_marked is { } m) Mark(m.Page, m.Boxes);
    }

    private void Place(int page, Border sheet)
    {
        sheet.Width = _sizes[page].Width * _zoom;
        sheet.Height = _sizes[page].Height * _zoom;
        Canvas.SetLeft(sheet, Left(page));
        Canvas.SetTop(sheet, _tops[page]);
    }

    /// <summary>The pages in view (and one on each side) have a sheet; the others' sheets go; what is missing is drawn.</summary>
    private void Look(bool keep = false)
    {
        if (_path is null || _tops.Length == 0) return;
        double top = Offset.Y, bottom = top + Math.Max(1, Viewport.Height);
        int first = Find(top), last = Find(bottom);
        int at = Find(top + Math.Max(1, Viewport.Height) / 3);
        if (keep && _current >= first && _current <= last) at = _current;
        if (at != _current)
        {
            _current = at;
            PageChanged?.Invoke(at);
        }
        int from = Math.Max(0, first - 1), to = Math.Min(_tops.Length - 1, last + 1);
        foreach (int page in _sheets.Keys.Where(p => p < from || p > to).ToList())
        {
            _canvas.Children.Remove(_sheets[page]);
            _sheets.Remove(page);
        }
        for (int page = from; page <= to; page++)
        {
            if (!_sheets.TryGetValue(page, out var sheet))
            {
                var picture = new Image { Stretch = Stretch.Fill };
                RenderOptions.SetBitmapInterpolationMode(picture, BitmapInterpolationMode.HighQuality);
                sheet = new Border { Child = picture, BoxShadow = BoxShadows.Parse("0 1 4 0 #33000000") };
                sheet[!Border.BackgroundProperty] = Leaf.Res("Card");
                _sheets[page] = sheet;
                _canvas.Children.Insert(0, sheet);
                Place(page, sheet);
            }
            if (_drawn.TryGetValue(page, out var d)) ((Image)sheet.Child!).Source = d.Bitmap;
        }
        Draw();
    }

    private int Find(double y)
    {
        int lo = 0, hi = _tops.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (_tops[mid] <= y) lo = mid;
            else hi = mid - 1;
        }
        return lo;
    }

    /// <summary>Draws what is in view and not drawn at this zoom, one page at a time, nearest the current page first.</summary>
    private void Draw()
    {
        if (!_drawing.IsCompleted) return;          // it looks again when that page is done
        var wanted = _sheets.Keys.Where(p => !_drawn.TryGetValue(p, out var d) || Math.Abs(d.Zoom - _zoom) > 0.001)
            .OrderBy(p => Math.Abs(p - Current)).ToList();
        if (wanted.Count == 0 || _path is not { } path || _source is not { } source) return;
        int page = wanted[0], serial = _serial;
        double zoom = _zoom, scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        double w = _sizes[page].Width * zoom * scale, h = _sizes[page].Height * zoom * scale;
        double shrink = Math.Min(1, Math.Sqrt(MostPixels / Math.Max(1, w * h)));
        int width = Math.Max(1, (int)(w * shrink)), height = Math.Max(1, (int)(h * shrink));
        _drawing = Run();

        async Task Run()
        {
            Bitmap? bitmap = null;
            try
            {
                bitmap = await Task.Run(() => ToBitmap(source.Render(path, page, width, height)));
            }
            catch (Exception e) when (e is ViewerProblem or IOException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
            {
                bitmap = null;          // the page stays an empty sheet; the others are drawn
                Failed.Add(page);
            }
            if (serial != _serial) bitmap?.Dispose();          // another file: its own pages are drawn next
            else
            {
                Keep(page, bitmap ?? new WriteableBitmap(new PixelSize(1, 1), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul), zoom);
                if (_sheets.TryGetValue(page, out var sheet)) ((Image)sheet.Child!).Source = _drawn[page].Bitmap;
            }
            Dispatcher.UIThread.Post(Draw, DispatcherPriority.Background);
        }
    }

    /// <summary>For the tests: pages the engine could not draw.</summary>
    public HashSet<int> Failed { get; } = new();

    private void Keep(int page, Bitmap bitmap, double zoom)
    {
        if (_drawn.Remove(page, out var old))
        {
            if (_sheets.TryGetValue(page, out var s)) ((Image)s.Child!).Source = null;
            old.Bitmap.Dispose();
        }
        _used.Remove(page);
        _drawn[page] = (bitmap, zoom);
        _used.AddLast(page);
        // at most Kept; a page in view (or next to it) is never let go, so that it is not drawn again and again (when more than
        // Kept are in view, at the smallest zoom, all of those are kept)
        for (var node = _used.First; node is not null && _used.Count > Kept;)
        {
            var next = node.Next;
            if (!_sheets.ContainsKey(node.Value))
            {
                _used.Remove(node);
                if (_drawn.Remove(node.Value, out var gone)) gone.Bitmap.Dispose();
            }
            node = next;
        }
    }

    /// <summary>BGRA, top row first, into a picture (off the window's thread).</summary>
    internal static Bitmap ToBitmap(PdfPicture p)
    {
        var handle = GCHandle.Alloc(p.Bgra, GCHandleType.Pinned);
        try { return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, handle.AddrOfPinnedObject(), new PixelSize(p.Width, p.Height), new Vector(96, 96), p.Stride); }
        finally { handle.Free(); }
    }
}
