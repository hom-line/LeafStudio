using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using DuplexScanPDF.Imaging;

namespace DuplexScanPDF.Shell.UI.Restore;

internal sealed class RestoreBackgroundCanvas : Control
{
    private static readonly IBrush Checker = CreateCheckerBrush();
    private static readonly Pen CursorOuter = new(Brushes.Black, 3);
    private static readonly Pen CursorInner = new(Brushes.White, 1);
    private const int BrushBatchSize = 32;
    private const int PreviewTileSize = 32;
    private readonly Func<string, string> _text;
    private readonly Queue<BrushStep> _brushSteps = new();
    private WriteableBitmap? _before, _after;
    private IPointer? _pointer;
    private PixelPoint _position;
    private bool _showOriginal;
    private TaskCompletionSource? _brushIdle;

    private enum BrushAction { Begin, Paint, End }
    private readonly record struct BrushStep(RestoreBackgroundEdit Edit, BrushAction Action,
        PixelPoint From, PixelPoint To, int Radius, bool Keep);
    private readonly record struct PreviewPatch(RepairRect Area, byte[] Data);

    public RestoreBackgroundCanvas(Func<string, string> text)
    {
        _text = text;
        Focusable = true;
        ClipToBounds = true;
        GotFocus += (_, _) => InvalidateVisual();
        LostFocus += (_, _) => InvalidateVisual();
        AutomationProperties.SetName(this, text("restore.bg.canvas"));
        UpdateHelp();
    }

    internal RestoreBackgroundEdit? Edit { get; private set; }
    internal bool Editable { get; set; }
    internal bool BrushActive => _brushIdle is not null || _pointer is not null;
    internal bool Keep { get; set; } = true;
    internal int Radius { get; private set; } = 24;
    internal bool ShowOriginal
    {
        get => _showOriginal;
        set
        {
            if (value == _showOriginal) return;
            FinishStroke();
            _showOriginal = value;
            InvalidateVisual();
        }
    }
    internal event Action? BrushChanged;

    private static IBrush CreateCheckerBrush()
    {
        var light = new SolidColorBrush(Color.FromRgb(236, 236, 236));
        var dark = new SolidColorBrush(Color.FromRgb(177, 177, 177));
        var drawing = new DrawingGroup();
        using (var context = drawing.Open())
        {
            context.FillRectangle(light, new Rect(0, 0, 24, 24));
            context.FillRectangle(dark, new Rect(0, 0, 12, 12));
            context.FillRectangle(dark, new Rect(12, 12, 12, 12));
        }
        return new DrawingBrush(drawing)
        {
            DestinationRect = new RelativeRect(0, 0, 24, 24, RelativeUnit.Absolute),
            TileMode = TileMode.Tile,
        };
    }

    internal void Show(RestoreBackgroundEdit? edit)
    {
        if (ReferenceEquals(Edit, edit)) return;
        FinishStroke();
        _before?.Dispose();
        _after?.Dispose();
        _before = _after = null;
        Edit = edit;
        if (edit is not null)
        {
            _before = (WriteableBitmap)RestoreViewModel.PreviewOf(edit.Preview).Bitmap;
            _after = (WriteableBitmap)RestoreViewModel.PreviewOf(edit.TransparentPreview).Bitmap;
            _position = new(edit.Mask.Width / 2, edit.Mask.Height / 2);
        }
        _showOriginal = false;
        UpdateHelp();
    }

    internal Rect ImageRect()
    {
        if (_before is null) return default;
        double scale = Math.Max(0, Math.Min((Bounds.Width - 32) / _before.Size.Width, (Bounds.Height - 32) / _before.Size.Height));
        double w = _before.Size.Width * scale, h = _before.Size.Height * scale;
        return new((Bounds.Width - w) / 2, (Bounds.Height - h) / 2, w, h);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Edit is not { } edit || (_showOriginal ? _before : _after) is not { } image) return;
        var rect = ImageRect();
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (rect.Width <= 0 || rect.Height <= 0) return;
        using var clip = context.PushClip(rect);
        using (context.PushTransform(Matrix.CreateTranslation(rect.X, rect.Y)))
            context.FillRectangle(Checker, new Rect(rect.Size));
        context.DrawImage(image, rect);
        if (Editable && !_showOriginal && IsFocused)
        {
            var point = new Point(rect.X + (_position.X + 0.5) * rect.Width / edit.Mask.Width,
                rect.Y + (_position.Y + 0.5) * rect.Height / edit.Mask.Height);
            double rx = Radius * rect.Width / edit.Mask.Width, ry = Radius * rect.Height / edit.Mask.Height;
            context.DrawEllipse(null, CursorOuter, point, rx, ry);
            context.DrawEllipse(null, CursorInner, point, rx, ry);
        }
    }

    private PixelPoint ToPixel(Point point)
    {
        var rect = ImageRect();
        var mask = Edit!.Mask;
        return new(Math.Clamp((int)((point.X - rect.X) * mask.Width / rect.Width), 0, mask.Width - 1),
            Math.Clamp((int)((point.Y - rect.Y) * mask.Height / rect.Height), 0, mask.Height - 1));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var p = e.GetPosition(this);
        if (!Editable || _showOriginal || _pointer is not null || Edit is null ||
            !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || !ImageRect().Contains(p)) return;
        Focus();
        _position = ToPixel(p);
        _pointer = e.Pointer;
        e.Pointer.Capture(this);
        QueueBrush(BrushAction.Begin, _position);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_pointer != e.Pointer || ImageRect().Width == 0) return;
        QueueBrush(BrushAction.Paint, ToPixel(e.GetPosition(this)));
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_pointer != e.Pointer) return;
        if (ImageRect().Width > 0) QueueBrush(BrushAction.Paint, ToPixel(e.GetPosition(this)));
        FinishStroke();
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_pointer == e.Pointer) FinishStroke();
    }

    internal void FinishStroke()
    {
        if (_pointer is not { } pointer) return;
        _pointer = null;
        QueueBrush(BrushAction.End, _position);
        if (pointer.Captured == this) pointer.Capture(null);
    }

    private void QueueBrush(BrushAction action, PixelPoint next)
    {
        var edit = Edit!;
        _brushSteps.Enqueue(new(edit, action, _position, next, Radius, Keep));
        _position = next;
        if (_brushIdle is { } pending)
        {
            edit.BrushSettled = pending.Task;
            return;
        }
        _brushIdle = new(TaskCreationOptions.RunContinuationsAsynchronously);
        edit.BrushSettled = _brushIdle.Task;
        BrushChanged?.Invoke();
        ScheduleBrushBatch();
    }

    private void ScheduleBrushBatch() => Dispatcher.UIThread.Post(async () =>
    {
        var edit = _brushSteps.Peek().Edit;
        var batch = new List<BrushStep>(BrushBatchSize);
        while (batch.Count < BrushBatchSize && _brushSteps.TryPeek(out var step) && ReferenceEquals(step.Edit, edit))
            batch.Add(_brushSteps.Dequeue());
        // Keep stroke order and mask history on one worker at a time. Only the preview tiles cross back to the UI.
        var patches = await Task.Run(() => PaintBatch(edit, batch));
        ApplyPatches(edit, patches);
        UpdateHelp();
        if (_brushSteps.Count != 0) ScheduleBrushBatch();
        else
        {
            var idle = _brushIdle!;
            _brushIdle = null;
            idle.SetResult();
            BrushChanged?.Invoke();
        }
    }, DispatcherPriority.Background);

    private static List<PreviewPatch> PaintBatch(RestoreBackgroundEdit edit, List<BrushStep> batch)
    {
        var mask = edit.Mask;
        var preview = edit.Preview;
        var tiles = new HashSet<PixelPoint>();
        foreach (var step in batch)
        {
            if (step.Action == BrushAction.End)
            {
                mask.EndStroke();
                continue;
            }
            if (step.Action == BrushAction.Begin) mask.BeginStroke();
            int dx = step.To.X - step.From.X, dy = step.To.Y - step.From.Y;
            int distance = Math.Max(Math.Abs(dx), Math.Abs(dy));
            int count = Math.Max(1, (int)Math.Ceiling(distance / Math.Max(1.0, step.Radius * 0.5)));
            for (int i = 1; i <= count; i++)
            {
                var dirty = mask.Paint(step.From.X + dx * i / count, step.From.Y + dy * i / count, step.Radius, step.Keep);
                if (dirty.Width == 0) continue;
                var area = PreviewArea(mask, preview, dirty);
                for (int y = area.Y / PreviewTileSize; y <= (area.Y + area.Height - 1) / PreviewTileSize; y++)
                    for (int x = area.X / PreviewTileSize; x <= (area.X + area.Width - 1) / PreviewTileSize; x++)
                        tiles.Add(new(x, y));
            }
        }
        var patches = new List<PreviewPatch>(tiles.Count);
        foreach (var tile in tiles)
        {
            int x = tile.X * PreviewTileSize, y = tile.Y * PreviewTileSize;
            int width = Math.Min(PreviewTileSize, preview.Width - x), height = Math.Min(PreviewTileSize, preview.Height - y);
            var patch = new RgbaImage(width, height);
            for (int row = 0; row < height; row++)
                Buffer.BlockCopy(preview.Data, ((y + row) * preview.Width + x) * 4, patch.Data, row * width * 4, width * 4);
            RestoreViewModel.UpdateBackgroundPixels(mask, patch, new(0, 0, width, height), previewSize: new(preview.Width, preview.Height),
                offset: new(x, y));
            patches.Add(new(new(x, y, width, height), patch.Data));
        }
        return patches;
    }

    private void ApplyPatches(RestoreBackgroundEdit edit, List<PreviewPatch> patches)
    {
        if (patches.Count == 0) return;
        var preview = edit.TransparentPreview;
        using var frame = ReferenceEquals(Edit, edit) ? _after?.Lock() : null;
        foreach (var (area, data) in patches)
        for (int row = 0; row < area.Height; row++)
        {
            int y = area.Y + row, length = area.Width * 4;
            Buffer.BlockCopy(data, row * length, preview.Data, (y * preview.Width + area.X) * 4, length);
            if (frame is not null)
                Marshal.Copy(data, row * length, frame.Address + y * frame.RowBytes + area.X * 4, length);
        }
    }

    internal void Undo(bool redo)
    {
        if (!Editable || _showOriginal || BrushActive || Edit is not { } edit) return;
        Redraw(redo ? edit.Mask.Redo() : edit.Mask.Undo());
        BrushChanged?.Invoke();
    }

    internal void ChangeRadius(int delta)
    {
        if (!Editable || _showOriginal) return;
        Radius = Math.Clamp(Radius + delta, 1, 128);
        UpdateHelp();
        BrushChanged?.Invoke();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!Editable || _showOriginal || Edit is not { } edit) return;
        if (e.Key == Key.Space && !BrushActive)
        {
            edit.Mask.BeginStroke();
            Redraw(edit.Mask.Paint(_position.X, _position.Y, Radius, Keep));
            edit.Mask.EndStroke();
            BrushChanged?.Invoke();
        }
        else if (_pointer is null && (e.Key is Key.Left or Key.Right or Key.Up or Key.Down))
        {
            int step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 1 : Math.Max(1, Radius / 2);
            int x = _position.X + (e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0);
            int y = _position.Y + (e.Key == Key.Up ? -step : e.Key == Key.Down ? step : 0);
            _position = new(Math.Clamp(x, 0, edit.Mask.Width - 1), Math.Clamp(y, 0, edit.Mask.Height - 1));
            UpdateHelp();
        }
        else return;
        e.Handled = true;
    }

    private void UpdateHelp()
    {
        string position = string.Format(CultureInfo.InvariantCulture, _text("restore.bg.position"), _position.X, _position.Y);
        AutomationProperties.SetHelpText(this, position + " " + _text("restore.bg.keys"));
        InvalidateVisual();
    }

    private void Redraw(RepairRect dirty)
    {
        if (dirty.Width == 0 || Edit is not { } edit || _after is null) return;
        var preview = edit.TransparentPreview;
        var area = PreviewArea(edit.Mask, preview, dirty);
        RestoreViewModel.UpdateBackgroundPixels(edit.Mask, preview, area);
        using (var frame = _after.Lock())
            for (int y = area.Y; y < area.Y + area.Height; y++)
                Marshal.Copy(preview.Data, (y * preview.Width + area.X) * 4,
                    frame.Address + y * frame.RowBytes + area.X * 4, area.Width * 4);
        InvalidateVisual();
    }

    private static RepairRect PreviewArea(BackgroundMask mask, RgbaImage preview, RepairRect dirty)
    {
        int left = Math.Max(0, (dirty.X - 1) * preview.Width / mask.Width);
        int top = Math.Max(0, (dirty.Y - 1) * preview.Height / mask.Height);
        int right = Math.Min(preview.Width, ((dirty.X + dirty.Width + 1) * preview.Width + mask.Width - 1) / mask.Width);
        int bottom = Math.Min(preview.Height, ((dirty.Y + dirty.Height + 1) * preview.Height + mask.Height - 1) / mask.Height);
        return new(left, top, right - left, bottom - top);
    }
}
