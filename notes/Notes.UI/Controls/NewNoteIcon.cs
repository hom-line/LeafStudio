using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Styling;

namespace DuplexScanPDF.Notes.UI.Controls;

/// <summary>S6.83l (K10 A): the paper and pen of 新筆記. Pointed at, the paper floats up a little and the pen draws a
/// line (about 0.4 s); with 減少動態效果 nothing moves. Drawn, not a picture, so it follows the theme.</summary>
public sealed class NewNoteIcon : Avalonia.Controls.Canvas
{
    public static readonly TimeSpan Length = TimeSpan.FromMilliseconds(400);
    private readonly Border _paper;
    private readonly Avalonia.Controls.Shapes.Path _pen, _line;
    private CancellationTokenSource? _playing;

    /// <summary>False with 減少動態效果 (asked each time, so a change in the settings counts at once).</summary>
    public Func<bool> AnimationsEnabled { get; set; } = () => true;
    /// <summary>How many times it moved (tests).</summary>
    public int Played { get; private set; }

    public NewNoteIcon()
    {
        Width = 28;
        Height = 28;
        IsHitTestVisible = false;
        _paper = new Border
        {
            Width = 16, Height = 20, CornerRadius = new CornerRadius(2), BorderThickness = new Thickness(1.6),
        };
        _paper[!Border.BorderBrushProperty] = DuplexScanPDF.Shell.UI.Design.Leaf.Res("OnPrimary");
        SetLeft(_paper, 4);
        SetTop(_paper, 4);
        // the line the pen draws, on the paper
        _line = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M 8,15 L 15,15"), StrokeThickness = 1.6, StrokeLineCap = PenLineCap.Round,
            StrokeDashArray = [7, 7], StrokeDashOffset = 0,
        };
        _line[!Shape.StrokeProperty] = DuplexScanPDF.Shell.UI.Design.Leaf.Res("OnPrimary");
        // the pen, slanted over the paper's lower right corner
        _pen = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M 15,22 L 24,9 L 26.5,10.8 L 17.5,23.8 L 14.6,24.6 Z"), StrokeThickness = 1.4,
        };
        _pen[!Shape.StrokeProperty] = DuplexScanPDF.Shell.UI.Design.Leaf.Res("OnPrimary");
        _pen[!Shape.FillProperty] = DuplexScanPDF.Shell.UI.Design.Leaf.Res("PrimaryFill");
        SetTop(_line, 0);
        SetLeft(_line, 0);
        SetTop(_pen, 0);
        SetLeft(_pen, 0);
        Children.Add(_paper);
        Children.Add(_line);
        Children.Add(_pen);
    }

    /// <summary>Pointed at (or focused by the keyboard): plays once, unless 減少動態效果 is on.</summary>
    public void Play()
    {
        if (!AnimationsEnabled()) return;
        _playing?.Cancel();
        var stop = _playing = new CancellationTokenSource();
        Played++;
        var ease = new CubicEaseOut();
        // the paper (and its line) float up 3 px and back; the pen comes in from the left; the line is drawn
        Run(Float(4), _paper, stop.Token);
        Run(Float(0), _line, stop.Token);
        Run(new Animation
        {
            Duration = Length, Easing = ease, FillMode = FillMode.None,
            Children = { Frame(0, LeftProperty, -6d), Frame(1, LeftProperty, 0d) },
        }, _pen, stop.Token);
        Run(new Animation
        {
            Duration = Length, FillMode = FillMode.None,
            Children = { Frame(0, Shape.StrokeDashOffsetProperty, 7d), Frame(1, Shape.StrokeDashOffsetProperty, 0d) },
        }, _line, stop.Token);

        Animation Float(double top) => new()
        {
            Duration = Length, Easing = ease, FillMode = FillMode.None,
            Children = { Frame(0, TopProperty, top), Frame(0.5, TopProperty, top - 3), Frame(1, TopProperty, top) },
        };
    }

    private static KeyFrame Frame(double cue, AvaloniaProperty property, object value) =>
        new() { Cue = new Cue(cue), Setters = { new Setter(property, value) } };

    private static async void Run(Animation animation, Visual target, CancellationToken stop)
    {
        try { await animation.RunAsync(target, stop); }
        catch (OperationCanceledException) { }
    }
}
