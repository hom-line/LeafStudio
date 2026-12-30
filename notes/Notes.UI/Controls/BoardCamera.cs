using Avalonia;

namespace DuplexScanPDF.Notes.UI.Controls;

/// <summary>VW1 (C2 A): the camera the whiteboard (<see cref="CanvasSurface"/>), the note graph (<see cref="GraphSurface"/>)
/// and the 專案畫布 share: where it looks (<see cref="X"/>, <see cref="Y"/>: the board point at the middle of the screen), how
/// close (<see cref="Zoom"/>), turning board points into screen points and back, and what part of the board is on screen.
/// Each surface keeps its own zoom limits.</summary>
public sealed class BoardCamera(double minZoom, double maxZoom)
{
    public double MinZoom { get; } = minZoom;
    public double MaxZoom { get; } = maxZoom;
    public double Zoom { get; private set; } = 1;
    public double X { get; private set; }
    public double Y { get; private set; }

    /// <summary>Puts the camera at a place (a saved view, or a test).</summary>
    public void Set(double zoom, double x, double y)
    {
        Zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        X = x;
        Y = y;
    }

    /// <summary>Shows the board rectangle (<paramref name="left"/>..<paramref name="right"/>, <paramref name="top"/>..
    /// <paramref name="bottom"/>) in a screen of <paramref name="size"/>, leaving <paramref name="roomX"/> / <paramref name="roomY"/>
    /// screen pixels free and zooming between <paramref name="fitMin"/> and <paramref name="fitMax"/>.</summary>
    public void Fit(double left, double top, double right, double bottom, Size size, double roomX, double roomY, double fitMin, double fitMax, double minScreen = 0)
    {
        double w = Math.Max(right - left, 1), h = Math.Max(bottom - top, 1);
        Zoom = Math.Clamp(Math.Min(Math.Max(size.Width - roomX, minScreen) / w, Math.Max(size.Height - roomY, minScreen) / h), fitMin, fitMax);
        X = (left + right) / 2;
        Y = (top + bottom) / 2;
    }

    /// <summary>Zooms by <paramref name="factor"/>, keeping the screen point <paramref name="at"/> (the middle when null) in place.</summary>
    public void ZoomBy(double factor, Point? at, Size size)
    {
        var p = at ?? new Point(size.Width / 2, size.Height / 2);
        var before = ToWorld(p, size);
        Zoom = Math.Clamp(Zoom * factor, MinZoom, MaxZoom);
        var after = ToWorld(p, size);
        X += before.X - after.X;
        Y += before.Y - after.Y;
    }

    /// <summary>Moves the picture by screen pixels.</summary>
    public void PanBy(double dx, double dy)
    {
        X -= dx / Zoom;
        Y -= dy / Zoom;
    }

    /// <summary>Brings the board point (<paramref name="x"/>, <paramref name="y"/>) to the middle of the screen.</summary>
    public void CenterOn(double x, double y)
    {
        X = x;
        Y = y;
    }

    public Point ToScreen(double x, double y, Size size) => new((x - X) * Zoom + size.Width / 2, (y - Y) * Zoom + size.Height / 2);
    public Point ToWorld(Point p, Size size) => new((p.X - size.Width / 2) / Zoom + X, (p.Y - size.Height / 2) / Zoom + Y);

    /// <summary>The part of the board on screen, grown by <paramref name="marginPx"/> screen pixels on each side.</summary>
    public Rect View(Size size, double marginPx = 0) =>
        new Rect(ToWorld(new Point(0, 0), size), ToWorld(new Point(size.Width, size.Height), size)).Inflate(marginPx / Zoom);
}
