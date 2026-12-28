using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using DuplexScanPDF.Imaging;

namespace DuplexScanPDF.Shell.UI.Restore;

/// <summary>The picture with a box for every document found (S4_8A_RESTORE_SPEC 5). Drag a corner to move it; click
/// inside a box to select it; right-click a box or press Delete to remove it. A box whose corners cross is drawn red.
/// Coordinates the view model sees are picture pixels.</summary>
public sealed class CornerEditor : Control
{
    public const double HandleRadius = 7, HitRadius = 14;
    private readonly RestoreViewModel _vm;
    private RestoreDoc? _dragDoc;
    private int _dragCorner = -1;

    public CornerEditor(RestoreViewModel vm)
    {
        _vm = vm;
        Focusable = true;
        ClipToBounds = true;
        _vm.DocsChanged += InvalidateVisual;
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(RestoreViewModel.SelectedDoc) or nameof(RestoreViewModel.SelectedSource)) InvalidateVisual();
        };
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new ControlAutomationPeer(this);

    /// <summary>Where the preview is drawn inside this control.</summary>
    internal Rect ImageRect()
    {
        if (_vm.SelectedSource is not { } s) return default;
        var size = s.Preview.Size;
        double pad = 16;
        double k = Math.Min((Bounds.Width - 2 * pad) / size.Width, (Bounds.Height - 2 * pad) / size.Height);
        if (!(k > 0)) return default;
        double w = size.Width * k, h = size.Height * k;
        return new Rect((Bounds.Width - w) / 2, (Bounds.Height - h) / 2, w, h);
    }

    /// <summary>Picture pixels to control coordinates.</summary>
    internal Point ToView(Pt p)
    {
        var s = _vm.SelectedSource!;
        var r = ImageRect();
        double k = r.Width / (s.Image.Width);
        return new Point(r.X + p.X * k, r.Y + p.Y * k);
    }

    internal Pt ToImage(Point p)
    {
        var s = _vm.SelectedSource!;
        var r = ImageRect();
        double k = s.Image.Width / r.Width;
        return new Pt((p.X - r.X) * k, (p.Y - r.Y) * k);
    }

    public override void Render(DrawingContext dc)
    {
        dc.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (_vm.SelectedSource is not { } s) return;
        var r = ImageRect();
        if (r.Width <= 0) return;
        dc.DrawImage(s.Preview, new Rect(s.Preview.Size), r);
        var accent = new SolidColorBrush(Color.FromRgb(0x42, 0x6D, 0x28));
        var other = new SolidColorBrush(Color.FromRgb(0x63, 0x99, 0x22));
        var bad = new SolidColorBrush(Color.FromRgb(0xD0, 0x30, 0x30));
        foreach (var doc in s.Docs)
        {
            bool selected = doc == _vm.SelectedDoc;
            var brush = doc.Corners.IsConvex ? selected ? accent : other : bad;
            var pts = doc.Corners.Corners.Select(ToView).ToArray();
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                g.BeginFigure(pts[0], true);
                for (int i = 1; i < 4; i++) g.LineTo(pts[i]);
                g.EndFigure(true);
            }
            dc.DrawGeometry(selected ? new SolidColorBrush(Color.FromArgb(40, 0x63, 0x99, 0x22)) : null, new Pen(Brushes.White, selected ? 5 : 4), geo);
            dc.DrawGeometry(null, new Pen(brush, selected ? 3 : 2), geo);
            foreach (var p in pts)
            {
                dc.DrawEllipse(Brushes.White, new Pen(brush, 2), p, HandleRadius, HandleRadius);
            }
            var label = new FormattedText(doc.Number.ToString(System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, Typeface.Default, 16, Brushes.White);
            var c = new Point(pts.Average(p => p.X), pts.Average(p => p.Y));
            dc.DrawEllipse(brush, null, c, 14, 14);
            dc.DrawText(label, new Point(c.X - label.Width / 2, c.Y - label.Height / 2));
        }
    }

    /// <summary>The corner under <paramref name="p"/> (selected document first), or null.</summary>
    internal (RestoreDoc Doc, int Corner)? HitCorner(Point p)
    {
        if (_vm.SelectedSource is not { } s) return null;
        foreach (var doc in s.Docs.OrderByDescending(d => d == _vm.SelectedDoc))
        {
            var c = doc.Corners.Corners;
            for (int i = 0; i < 4; i++)
            {
                var v = ToView(c[i]);
                if (Math.Abs(v.X - p.X) <= HitRadius && Math.Abs(v.Y - p.Y) <= HitRadius) return (doc, i);
            }
        }
        return null;
    }

    internal RestoreDoc? HitDoc(Point p)
    {
        if (_vm.SelectedSource is not { } s || ImageRect().Width <= 0) return null;
        var q = ToImage(p);
        return s.Docs.Where(d => d.Corners.Contains(q)).OrderBy(d => d.Corners.Area).FirstOrDefault();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (_vm.Busy || _vm.SelectedSource is null) return;
        var p = e.GetPosition(this);
        var point = e.GetCurrentPoint(this);
        if (point.Properties.IsRightButtonPressed)
        {
            if (HitDoc(p) is { } d) _vm.Delete(d);
            e.Handled = true;
            return;
        }
        if (HitCorner(p) is { } hit)
        {
            _dragDoc = hit.Doc;
            _dragCorner = hit.Corner;
            if (_vm.SelectedDoc != hit.Doc) _vm.Select(hit.Doc);
            e.Pointer.Capture(this);
            e.Handled = true;
        }
        else if (HitDoc(p) is { } doc)
        {
            _vm.Select(doc);
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragDoc is null) return;
        _vm.MoveCorner(_dragDoc, _dragCorner, ToImage(e.GetPosition(this)));
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragDoc is null) return;
        _dragDoc = null;
        _dragCorner = -1;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key is Key.Delete or Key.Back && _vm.SelectedDoc is { } d)
        {
            _vm.Delete(d);
            e.Handled = true;
        }
    }
}

/// <summary>Before (straightened, colours as photographed) and after (light repaired) of the selected document, split
/// by a divider the user drags.</summary>
public sealed class CompareView : Control
{
    private readonly RestoreViewModel _vm;
    private bool _dragging;

    public CompareView(RestoreViewModel vm)
    {
        _vm = vm;
        ClipToBounds = true;
        _vm.DocsChanged += InvalidateVisual;
        _vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(RestoreViewModel.SelectedDoc)) InvalidateVisual(); };
    }

    /// <summary>Divider position, 0 (all after) to 1 (all before).</summary>
    public double Divider { get; set; } = 0.5;

    internal Rect ImageRect(Bitmap b)
    {
        double pad = 16;
        double k = Math.Min((Bounds.Width - 2 * pad) / b.Size.Width, (Bounds.Height - 2 * pad) / b.Size.Height);
        if (!(k > 0)) return default;
        double w = b.Size.Width * k, h = b.Size.Height * k;
        return new Rect((Bounds.Width - w) / 2, (Bounds.Height - h) / 2, w, h);
    }

    public override void Render(DrawingContext dc)
    {
        dc.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (_vm.SelectedDoc is not { GeometryBitmap: { } before, ResultBitmap: { } after }) return;
        var r = ImageRect(after);
        if (r.Width <= 0) return;
        double x = r.X + r.Width * Divider;
        using (dc.PushClip(new Rect(r.X, r.Y, x - r.X, r.Height))) dc.DrawImage(before, new Rect(before.Size), r);
        using (dc.PushClip(new Rect(x, r.Y, r.Right - x, r.Height))) dc.DrawImage(after, new Rect(after.Size), r);
        dc.DrawLine(new Pen(Brushes.White, 4), new Point(x, r.Y), new Point(x, r.Bottom));
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(0x42, 0x6D, 0x28)), 2), new Point(x, r.Y), new Point(x, r.Bottom));
        dc.DrawEllipse(Brushes.White, new Pen(new SolidColorBrush(Color.FromRgb(0x42, 0x6D, 0x28)), 2), new Point(x, r.Center.Y), 10, 10);
    }

    private void MoveTo(Point p)
    {
        if (_vm.SelectedDoc?.ResultBitmap is not { } after) return;
        var r = ImageRect(after);
        if (r.Width <= 0) return;
        Divider = Math.Clamp((p.X - r.X) / r.Width, 0, 1);
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _dragging = true;
        e.Pointer.Capture(this);
        MoveTo(e.GetPosition(this));
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragging) MoveTo(e.GetPosition(this));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragging = false;
        e.Pointer.Capture(null);
    }
}
