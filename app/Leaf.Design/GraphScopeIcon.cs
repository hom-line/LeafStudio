using Avalonia;
using Avalonia.Media;
using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Shell.UI.Design;

/// <summary>Which notes the relationship graph shows (S4.10 R5 spec 4.2, D138 A).</summary>
public enum GraphScope { All, Near1, Near2 }

/// <summary>S4.10 R5 (spec 4.2, D138 A): the relationship graph's scope and filters in one icon - a small network.
/// <list type="bullet">
/// <item>All: five dots joined by a few lines.</item>
/// <item>One step around this note: a filled dot in the middle and one ring of dots, each joined to it.</item>
/// <item>Two steps: the same with a second, outer ring.</item>
/// <item>Recordings only: a small microphone at the bottom right, in the accent colour.</item>
/// <item>Unlinked notes only: the lines are gone, only loose dots are left.</item>
/// </list>
/// A change takes 0.2 s: rings grow out from the middle, lines and the microphone fade (none when animations are off).</summary>
public sealed class GraphScopeIcon : StateIcon
{
    public const double Seconds = 0.2;
    private GraphScope _scope = GraphScope.All, _wasScope = GraphScope.All;
    private bool _recording, _wasRecording, _orphans, _wasOrphans;

    private static readonly Point Middle = new(11, 11);
    private static readonly Point[] Network = [new(4, 5), new(12, 3.5), new(19, 7), new(7, 15), new(16, 16)];
    private static readonly (int A, int B)[] NetworkLinks = [(0, 1), (1, 2), (0, 3), (3, 4), (2, 4)];

    public GraphScopeIcon() => StateChanged(false);

    public GraphScope Scope => _scope;
    public bool RecordingOnly => _recording;
    public bool OrphansOnly => _orphans;
    public override double Duration => Seconds;

    public void SetState(GraphScope scope, bool recordingOnly, bool orphansOnly, bool animate = true)
    {
        if (scope == _scope && recordingOnly == _recording && orphansOnly == _orphans) return;
        (_wasScope, _wasRecording, _wasOrphans) = (_scope, _recording, _orphans);
        (_scope, _recording, _orphans) = (scope, recordingOnly, orphansOnly);
        StateChanged(animate);
    }

    public static string Key(GraphScope scope) => scope switch { GraphScope.Near1 => "near1", GraphScope.Near2 => "near2", _ => "all" };

    public override string Describe(bool english) => Describe(_scope, _recording, _orphans, english);

    public static string Describe(GraphScope scope, bool recordingOnly, bool orphansOnly, bool english)
    {
        string lang = ShellText.Lang(english);
        string what = ShellText.Get(lang, "graphicon." + Key(scope))
            + (recordingOnly ? ShellText.Get(lang, "graphicon.recording") : "")
            + (orphansOnly ? ShellText.Get(lang, "graphicon.orphans") : "");
        return string.Format(ShellText.Get(lang, "graphicon.describe"), what);
    }

    protected override void DrawFrame(DrawingContext ctx, double t, double width)
    {
        var ink = Foreground ?? Brushes.Black;
        // the scope: cross-fade between different scopes, rings growing out from the middle
        bool scopeChanges = t < 1 && _wasScope != _scope;
        double links = Lerp(_wasOrphans ? 0 : 1, _orphans ? 0 : 1, t);
        // recordings only: the network shrinks towards the top left to make room for a small microphone
        double mic = Lerp(_wasRecording ? 1 : 0, _recording ? 1 : 0, t);
        double k = 1 - 0.2 * mic;
        using (ctx.PushTransform(Matrix.CreateTranslation(-1, -1) * Matrix.CreateScale(k, k) * Matrix.CreateTranslation(1, 1)))
        {
            if (scopeChanges)
                using (ctx.PushOpacity(1 - t)) DrawScope(ctx, ink, _wasScope, 1, links, width);
            using (ctx.PushOpacity(scopeChanges ? t : 1)) DrawScope(ctx, ink, _scope, scopeChanges ? t : 1, links, width);
        }
        if (mic > 0)
            using (ctx.PushOpacity(mic)) Microphone(ctx, Stroke(Accent ?? ink, width));
    }

    private void DrawScope(DrawingContext ctx, IBrush ink, GraphScope scope, double grow, double links, double width)
    {
        var line = Stroke(ink, width * 0.75);
        if (scope == GraphScope.All)
        {
            if (links > 0)
                using (ctx.PushOpacity(links))
                    foreach (var (a, b) in NetworkLinks) ctx.DrawLine(line, Network[a], Network[b]);
            foreach (var p in Network) ctx.DrawEllipse(ink, null, p, 1.8, 1.8);
            return;
        }
        int rings = scope == GraphScope.Near2 ? 2 : 1;
        for (int ring = 1; ring <= rings; ring++)
        {
            double radius = (ring == 1 ? 5.2 : 9) * grow;
            int dots = ring == 1 ? 5 : 7;
            double turn = ring == 1 ? -Math.PI / 2 : -Math.PI / 2 + Math.PI / dots;
            for (int i = 0; i < dots; i++)
            {
                double a = turn + i * 2 * Math.PI / dots;
                var p = new Point(Middle.X + radius * Math.Cos(a), Middle.Y + radius * Math.Sin(a));
                if (links > 0)
                {
                    // ring 1 joins the middle; ring 2 joins the nearest ring-1 direction
                    double inner = ring == 1 ? 0 : 5.2 * grow;
                    var q = new Point(Middle.X + inner * Math.Cos(a), Middle.Y + inner * Math.Sin(a));
                    using (ctx.PushOpacity(links)) ctx.DrawLine(line, q, p);
                }
                ctx.DrawEllipse(ink, null, p, ring == 1 ? 1.6 : 1.3, ring == 1 ? 1.6 : 1.3);
            }
        }
        ctx.DrawEllipse(Accent ?? ink, null, Middle, 2.4, 2.4);
    }

    private static void Microphone(DrawingContext ctx, Pen pen)
    {
        // a capsule with a cradle and a stem, in the bottom-right corner
        ctx.DrawRectangle(null, pen, new Rect(17.6, 14.2, 3.2, 5), 1.6, 1.6);
        var g = new StreamGeometry();
        using (var s = g.Open())
        {
            s.BeginFigure(new Point(16.2, 18.2), false);
            s.ArcTo(new Point(22.2, 18.2), new Size(3, 3), 0, false, SweepDirection.CounterClockwise);
            s.EndFigure(false);
            s.BeginFigure(new Point(19.2, 21.2), false); s.LineTo(new Point(19.2, 22.6)); s.EndFigure(false);
        }
        ctx.DrawGeometry(null, pen, g);
    }
}
