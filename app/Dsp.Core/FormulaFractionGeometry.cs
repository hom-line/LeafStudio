namespace DuplexScanPDF.Dsp;

/// <summary>Only the fields used by formula_tools.fraction_parts_from_strokes.</summary>
public sealed record FormulaGeometryStroke(bool IsInk, double X, double Y, double W, double H,
    IReadOnlyList<(double X, double Y)> Points);

/// <summary>Shared fraction grouping for the collection editor and native formula OCR.</summary>
public static class FormulaFractionGeometry
{
    /// <returns>Indices into <paramref name="strokes"/>, preserving their original order.</returns>
    public static (IReadOnlyList<int> Above, int Bar, IReadOnlyList<int> Below)? FractionParts(
        IReadOnlyList<FormulaGeometryStroke> strokes, double pageWidth = 900, double pageHeight = 1200)
    {
        var ink = Enumerable.Range(0, strokes.Count)
            .Where(i => strokes[i].IsInk && strokes[i].Points.Count > 0).ToList();
        if (ink.Count < 3) return null;

        bool IsBar(int index)
        {
            var a = strokes[index];
            double physicalW = a.W * pageWidth, physicalH = a.H * pageHeight;
            if (physicalW < 15 || physicalW < 2.7 * Math.Max(physicalH, 1.5)) return false;
            var pts = a.Points;
            return pts.Count >= 2 && pts.Max(p => p.X) - pts.Min(p => p.X) > .48
                && pts.Max(p => p.Y) - pts.Min(p => p.Y) < .43;
        }

        foreach (int barIndex in ink.Where(IsBar).OrderByDescending(i => strokes[i].W))
        {
            var bar = strokes[barIndex];
            double bx0 = bar.X - bar.W / 2, bx1 = bar.X + bar.W / 2;
            double left = bx0 - Math.Max(.028, bar.W * .60), right = bx1 + Math.Max(.028, bar.W * .60);
            var above = new List<int>();
            var below = new List<int>();
            foreach (int index in ink)
            {
                var a = strokes[index];
                if (index == barIndex || a.X + a.W / 2 < left || a.X - a.W / 2 > right) continue;
                if (Math.Abs(a.Y - bar.Y) > .15) continue;
                if (a.Y + a.H / 2 <= bar.Y + Math.Max(.007, bar.H * .4) && a.Y < bar.Y) above.Add(index);
                else if (a.Y - a.H / 2 >= bar.Y - Math.Max(.007, bar.H * .4) && a.Y > bar.Y) below.Add(index);
            }
            if (above.Count > 0 && below.Count > 0) return (above, barIndex, below);
        }
        return null;
    }
}
