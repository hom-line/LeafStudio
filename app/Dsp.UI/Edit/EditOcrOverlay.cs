using Avalonia;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using DuplexScanPDF.Collection;
using Avalonia.Media;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Shell.UI.Workspace;

namespace DuplexScanPDF.Shell.UI.Edit;

internal sealed class EditOcrOverlay : PageCanvas
{
    private static readonly Pen Light = new(Brushes.White, 2);
    private static readonly Pen Dark = new(Brushes.Black, 5);
    private static readonly Pen Line = new(new SolidColorBrush(Color.Parse("#147E86")), 1.5);
    private static readonly Pen SelectedLine = new(new SolidColorBrush(Color.Parse("#1263B1")), 2);
    private static readonly IBrush SelectedFill = new SolidColorBrush(Color.Parse("#331263B1"));
    private IReadOnlyList<EditOcrLine> _lines = [], _preview = [];
    private EditOcrLine? _selected;
    private OcrBounds? _position;

    private Bitmap? _repairPicture;
    private PageObject? _previewPatch, _previewText;
    private string? _previewCorrection;

    internal void SetRepairPreview(EditRepairPreview? preview, string? correction)
    {
        _repairPicture?.Dispose();
        _repairPicture = preview?.TakePicture() is { } picture ? PagePixels.ToBitmap(picture) : null;
        _previewPatch = preview?.Patch;
        _previewText = preview?.Text;
        _previewCorrection = correction;
        InvalidateVisual();
    }

    protected override bool IncludePageObject(PageObject obj) =>
        _previewCorrection is null || obj.Correction?.LineKey != _previewCorrection;

    protected override void DrawPatchPreview(DrawingContext dc, Rect page)
    {
        if (_repairPicture is not { } bitmap || _previewPatch is not { } patch) return;
        var leftTop = ToView(patch.X - patch.W / 2, patch.Y - patch.H / 2);
        dc.DrawImage(bitmap, new Rect(bitmap.Size), new Rect(leftTop, new Size(patch.W * page.Width, patch.H * page.Height)));
    }

    protected override void DrawTextPreview(DrawingContext dc, Rect page)
    {
        if (_previewText is { } text) DrawObject(dc, text, page);
    }

    internal (int X, int Y) KeyboardCursor { get; set; }
    internal (int X, int Y)? KeyboardStart { get; set; }
    internal OcrBounds? SelectionBounds { get; set; }
    internal bool UseOcrLines { get; set; }
    internal event Action<EditOcrLine>? LinePressed;

    internal void SetLines(IReadOnlyList<EditOcrLine> lines, EditOcrLine? selected)
    {
        _lines = lines;
        _selected = selected;
        InvalidateVisual();
    }

    internal void SetPreview(IReadOnlyList<EditOcrLine> lines, OcrBounds? position)
    {
        _preview = lines;
        _position = position;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (UseOcrLines && Brush is null && !MarqueeMode && e.KeyModifiers == KeyModifiers.None &&
            e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && PageRect.Contains(e.GetPosition(this)))
        {
            var (x, y) = ToPage(e.GetPosition(this));
            var hit = _lines.LastOrDefault(line => line.Bounds is var bounds &&
                x >= bounds.Left && x <= bounds.Right && y >= bounds.Top && y <= bounds.Bottom);
            if (hit is not null)
            {
                Focus();
                LinePressed?.Invoke(hit);
                e.Handled = true;
                return;
            }
        }
        base.OnPointerPressed(e);
    }

    internal EditOcrOverlay(Func<IPdfEngine?> engine, Func<AlgoHost?> algo) : base(engine, algo)
    {
        PropertyChanged += (_, e) => { if (e.Property == IsFocusedProperty) InvalidateVisual(); };
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var page = PageRect;
        if (page.Width <= 0 || page.Height <= 0) return;
        using var clip = context.PushClip(page.Inflate(4));
        foreach (var line in _lines) DrawLine(context, line, line == _selected);
        foreach (var line in _preview) DrawLine(context, line, selected: true);
        if (SelectionBounds is { } selection) DrawBox(context, selection);
        if (_position is { } position) DrawBox(context, position);
        if (Marquee is { } drag) DrawBox(context, new(drag.Left, drag.Top, drag.Right, drag.Bottom));
        if (!IsFocused || !MarqueeMode) return;
        DoubleRectangle(context, page);
        var (w, h) = PictureSize;
        var cursor = ToView(KeyboardCursor.X / (double)w, KeyboardCursor.Y / (double)h);
        if (KeyboardStart is { } origin)
        {
            var a = ToView(origin.X / (double)w, origin.Y / (double)h);
            DoubleRectangle(context, new Rect(a, cursor).Normalize());
        }
        var a1 = cursor - new Vector(6, 0);
        var a2 = cursor + new Vector(6, 0);
        var b1 = cursor - new Vector(0, 6);
        var b2 = cursor + new Vector(0, 6);
        context.DrawLine(Dark, a1, a2);
        context.DrawLine(Dark, b1, b2);
        context.DrawLine(Light, a1, a2);
        context.DrawLine(Light, b1, b2);
    }

    private void DrawLine(DrawingContext context, EditOcrLine line, bool selected)
    {
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(ToView(line.Corners[0].X, line.Corners[0].Y), selected);
            for (int i = 1; i < line.Corners.Count; i++)
                path.LineTo(ToView(line.Corners[i].X, line.Corners[i].Y));
            path.EndFigure(true);
        }
        context.DrawGeometry(selected ? SelectedFill : null, selected ? SelectedLine : Line, geometry);
    }

    private void DrawBox(DrawingContext context, OcrBounds bounds) =>
        DoubleRectangle(context, new Rect(ToView(bounds.Left, bounds.Top), ToView(bounds.Right, bounds.Bottom)).Normalize());

    private static void DoubleRectangle(DrawingContext context, Rect rect)
    {
        context.DrawRectangle(null, Dark, rect);
        context.DrawRectangle(null, Light, rect);
    }
}
