namespace DuplexScanPDF.Collection;

public sealed partial record PageObject
{
    /// <summary>Annotation.clamped: X, Y into 0..1; W, H into 0.006..1.5; Opacity into 0..100; (S4.3a) FontSize into
    /// 6..144, MosaicStrength into 1..3, and for ink and mosaic StrokeWidth into 0.2..24 (render_object clamps
    /// those before drawing). A shape's or picture's width and angle stay as S4.2 kept them.</summary>
    public PageObject Clamped() => this with
    {
        X = Math.Clamp(X, 0.0, 1.0),
        Y = Math.Clamp(Y, 0.0, 1.0),
        W = Math.Clamp(W, 0.006, 1.5),
        H = Math.Clamp(H, 0.006, 1.5),
        Opacity = Math.Clamp(Opacity, 0, 100),
        FontSize = Math.Clamp(FontSize, 6, 144),
        MosaicStrength = Math.Clamp(MosaicStrength, 1, 3),
        StrokeWidth = Kind is "ink" or "mosaic" ? Math.Clamp(StrokeWidth, 0.2, 24.0) : StrokeWidth,
        // a private copy: the caller's list must not be shared with the document's undo snapshots
        Points = Points?.ToArray(),
    };

    /// <summary>False when a number is NaN or infinite (Math.Clamp lets NaN through), the angle is absurd, or there
    /// are too many points or characters.</summary>
    internal bool HasFiniteNumbers() =>
        double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(W) && double.IsFinite(H) && double.IsFinite(StrokeWidth)
        && StrokeWidth >= 0 && StrokeWidth <= 1000 && Angle is > -100_000 and < 100_000
        && (Text is null || Text.Length <= MaxTextLength)
        && (Points is null || (Points.Count <= (Kind is "ink" or "mosaic" ? MaxStrokePoints : 64)
            && Points.All(p => double.IsFinite(p.X) && double.IsFinite(p.Y) && Math.Abs(p.X) <= 1000 && Math.Abs(p.Y) <= 1000
                && (p.Pressure is null || double.IsFinite(p.Pressure.Value)))));
}
