using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using DuplexScanPDF.Imaging;

namespace DuplexScanPDF.Shell.UI.Restore;

/// <summary>Selection overlay for the corrected result. Edges use full-resolution image coordinates.</summary>
public sealed class RestoreRegionEditor : Control
{
    private static readonly Pen Outer = new(Brushes.White, 5);
    private static readonly Pen Inner = new(Brushes.Black, 2);
    private readonly RestoreViewModel _vm;
    private readonly Image _picture;
    private readonly Func<string, string> _text;
    private PixelPoint _cursor;
    private PixelPoint? _anchor;
    private IPointer? _drag;

    internal RestoreRegionEditor(RestoreViewModel vm, Image picture, Func<string, string> text)
    {
        _vm = vm;
        _picture = picture;
        _text = text;
        Focusable = true;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Cross);
        GotFocus += (_, _) => InvalidateVisual();
        LostFocus += (_, _) => InvalidateVisual();
        UpdateGesture();
    }

    internal int Highlighted { get; set; } = -1;

    internal Rect ImageRect()
    {
        if (_picture.Source is not { } source || _picture.TranslatePoint(default, this) is not { } origin ||
            _picture.Bounds.Width <= 0 || _picture.Bounds.Height <= 0) return default;
        double scale = Math.Min(_picture.Bounds.Width / source.Size.Width, _picture.Bounds.Height / source.Size.Height);
        double w = source.Size.Width * scale, h = source.Size.Height * scale;
        return new(origin.X + (_picture.Bounds.Width - w) / 2, origin.Y + (_picture.Bounds.Height - h) / 2, w, h);
    }

    internal Point ToView(PixelPoint p)
    {
        var r = ImageRect();
        var image = _vm.SelectedDoc!.Result!;
        return new(r.X + r.Width * p.X / image.Width, r.Y + r.Height * p.Y / image.Height);
    }

    private PixelPoint ToPixel(Point p)
    {
        var rect = ImageRect();
        var image = _vm.SelectedDoc!.Result!;
        return new((int)Math.Round(Math.Clamp((p.X - rect.X) / rect.Width, 0, 1) * image.Width),
                   (int)Math.Round(Math.Clamp((p.Y - rect.Y) / rect.Height, 0, 1) * image.Height));
    }

    internal bool Abandon()
    {
        if (_anchor is null) return false;
        _anchor = null;
        var pointer = _drag;
        _drag = null;
        pointer?.Capture(null);
        UpdateGesture();
        return true;
    }

    internal void ResetGesture()
    {
        Abandon();
        _cursor = default;
        UpdateGesture();
    }

    private void UpdateGesture()
    {
        string position = _anchor is { } anchor
            ? string.Format(CultureInfo.InvariantCulture, _text("restore.retouch.cursorAnchor"), _cursor.X, _cursor.Y, anchor.X, anchor.Y)
            : string.Format(CultureInfo.InvariantCulture, _text("restore.retouch.cursor"), _cursor.X, _cursor.Y);
        AutomationProperties.SetHelpText(this, position + " " + _text("restore.retouch.keyboard"));
        InvalidateVisual();
    }

    private void Complete()
    {
        if (_anchor is not { } a) return;
        var rect = new RepairRect(a.X, a.Y, _cursor.X - a.X, _cursor.Y - a.Y);
        Abandon();
        _vm.AddRegion(rect);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var p = e.GetPosition(this);
        if (_vm.Busy || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || !ImageRect().Contains(p)) return;
        Abandon();
        Focus();
        _cursor = ToPixel(p);
        _anchor = _cursor;
        _drag = e.Pointer;
        e.Pointer.Capture(this);
        UpdateGesture();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_drag != e.Pointer || ImageRect().Width == 0) return;
        _cursor = ToPixel(e.GetPosition(this));
        UpdateGesture();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_drag != e.Pointer) return;
        if (ImageRect().Width > 0)
        {
            _cursor = ToPixel(e.GetPosition(this));
            if (_cursor == _anchor) Abandon();
            else Complete();
        }
        else Abandon();
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_drag != e.Pointer) return;
        _drag = null;
        Abandon();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_vm.Busy || _vm.SelectedDoc?.Result is not { } image) return;
        int step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1;
        var movement = e.Key switch
        {
            Key.Left => new PixelPoint(-step, 0),
            Key.Right => new PixelPoint(step, 0),
            Key.Up => new PixelPoint(0, -step),
            Key.Down => new PixelPoint(0, step),
            _ => default,
        };
        if (movement != default)
        {
            _cursor = new(Math.Clamp(_cursor.X + movement.X, 0, image.Width),
                          Math.Clamp(_cursor.Y + movement.Y, 0, image.Height));
        }
        else if (e.Key == Key.Enter)
        {
            if (_anchor is null) _anchor = _cursor;
            else Complete();
        }
        else return;
        UpdateGesture();
        e.Handled = true;
    }

    public override void Render(DrawingContext dc)
    {
        var rect = ImageRect();
        if (rect.Width <= 0 || _vm.SelectedDoc is not { } doc) return;
        dc.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var pending = doc.Retouch.Pending;
        for (int i = 0; i < pending.Count; i++)
        {
            var p = pending[i];
            DrawBox(new(p.X, p.Y), new(p.X + p.Width, p.Y + p.Height), i == Highlighted ? new Pen(Brushes.Black, 3) : Inner);
        }
        if (_anchor is { } a) DrawBox(a, _cursor, Inner);
        if (IsFocused)
        {
            dc.DrawRectangle(null, Outer, rect);
            dc.DrawRectangle(null, Inner, rect);
            var p = ToView(_cursor);
            var h = new Vector(6, 0);
            var v = new Vector(0, 6);
            foreach (var pen in new[] { Outer, Inner })
            {
                dc.DrawLine(pen, p - h, p + h);
                dc.DrawLine(pen, p - v, p + v);
            }
        }

        void DrawBox(PixelPoint a, PixelPoint b, Pen pen)
        {
            var p = ToView(a);
            var q = ToView(b);
            var box = new Rect(new Point(Math.Min(p.X, q.X), Math.Min(p.Y, q.Y)), new Point(Math.Max(p.X, q.X), Math.Max(p.Y, q.Y)));
            dc.DrawRectangle(null, Outer, box);
            dc.DrawRectangle(null, pen, box);
        }
    }
}
