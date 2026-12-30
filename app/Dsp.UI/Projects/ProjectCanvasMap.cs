using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>VW2a (D7 A): the small map at the bottom right of the 畫布, <see cref="W"/> × <see cref="H"/>. It draws the whole canvas
/// as boxes of colour and a frame round what is on screen; a click or a drag there takes the camera to that place. It is drawn
/// again only when the camera stops or the cards change (<see cref="Update"/>), not on every frame. It hides itself when the whole
/// canvas is on screen.</summary>
public sealed class ProjectCanvasMap : Control
{
    public const double W = 180, H = 120, Room = 6;

    private readonly ProjectCanvasSurface _surface;
    private bool _dragging;

    public ProjectCanvasMap(ProjectCanvasSurface surface)
    {
        _surface = surface;
        Width = W;
        Height = H;
        Cursor = new Cursor(StandardCursorType.Hand);
        IsVisible = false;
    }

    /// <summary>Turned off with the button (kept with the canvas).</summary>
    public bool Off { get; set; }
    /// <summary>The whole canvas is on screen, so the map is not needed (tests).</summary>
    public bool AllOnScreen { get; private set; }
    /// <summary>How many times it was drawn (tests).</summary>
    public int Drawn { get; private set; }

    /// <summary>The camera stopped or the cards changed: shown or hidden, and drawn again.</summary>
    public void Update()
    {
        var l = _surface.Layout;
        if (l is not { Cards.Count: > 0 })
        {
            AllOnScreen = true;
            IsVisible = false;
            return;
        }
        var (left, top, right, bottom) = l.Extent();
        var view = _surface.ViewRect;
        AllOnScreen = view.Contains(new Rect(left, top, Math.Max(right - left, 1), Math.Max(bottom - top, 1)));
        IsVisible = !Off && !AllOnScreen;
        InvalidateVisual();
    }

    /// <summary>Board units to the map: scale and offset (the whole canvas and what is on screen both fit).</summary>
    private (double Scale, double Ox, double Oy) Fit()
    {
        var l = _surface.Layout!;
        var (left, top, right, bottom) = l.Extent();
        var v = _surface.ViewRect;
        left = Math.Min(left, v.Left);
        top = Math.Min(top, v.Top);
        right = Math.Max(right, v.Right);
        bottom = Math.Max(bottom, v.Bottom);
        double s = Math.Min((W - 2 * Room) / Math.Max(right - left, 1), (H - 2 * Room) / Math.Max(bottom - top, 1));
        double ox = Room + ((W - 2 * Room) - (right - left) * s) / 2 - left * s;
        double oy = Room + ((H - 2 * Room) - (bottom - top) * s) / 2 - top * s;
        return (s, ox, oy);
    }

    public override void Render(DrawingContext dc)
    {
        var page = this.TryFindResource(LeafColors.Key("Card"), ActualThemeVariant, out var v) && v is IBrush b ? b : Brushes.White;
        var line = this.TryFindResource(LeafColors.Key("Line"), ActualThemeVariant, out var lv) && lv is IBrush lb ? lb : Brushes.Gray;
        dc.DrawRectangle(page, new Pen(line, 1), new Rect(0, 0, W, H), 6, 6);
        if (_surface.Layout is not { Cards.Count: > 0 } l) return;
        Drawn++;
        var (s, ox, oy) = Fit();
        var brushes = new Dictionary<Color, IBrush>();
        using (dc.PushClip(new Rect(1, 1, W - 2, H - 2)))
        {
            for (int i = 0; i < l.Cards.Count; i++)
            {
                var color = ProjectCanvasSurface.ColorOf(l.Cards[i]);
                if (!brushes.TryGetValue(color, out var brush)) brushes[color] = brush = new SolidColorBrush(color, 0.75);
                dc.FillRectangle(brush, new Rect(l.X[i] * s + ox, l.Y[i] * s + oy, Math.Max(ProjectCanvas.CardW * s, 1), Math.Max(l.HeightOf(i) * s, 1)));
            }
            var view = _surface.ViewRect;
            var frame = new Rect(view.X * s + ox, view.Y * s + oy, view.Width * s, view.Height * s);
            var accent = this.TryFindResource(LeafColors.Key("Accent"), ActualThemeVariant, out var av) && av is IBrush ab ? ab : Brushes.SteelBlue;
            dc.DrawRectangle(null, new Pen(accent, 1.5), frame);
        }
    }

    /// <summary>A point on the map in board units (tests).</summary>
    public Point ToBoard(Point map)
    {
        var (s, ox, oy) = Fit();
        return new Point((map.X - ox) / s, (map.Y - oy) / s);
    }

    /// <summary>A click or drag on the map: the camera goes there.</summary>
    public void GoTo(Point map)
    {
        if (_surface.Layout is not { Cards.Count: > 0 }) return;
        var board = ToBoard(map);
        _surface.CenterOn(board.X, board.Y);
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _dragging = true;
        e.Pointer.Capture(this);
        GoTo(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragging) GoTo(e.GetPosition(this));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragging = false;
        e.Pointer.Capture(null);
    }
}
