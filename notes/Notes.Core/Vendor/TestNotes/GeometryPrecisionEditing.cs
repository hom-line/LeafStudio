using System;
using System.Collections.Generic;
using System.Linq;

namespace TestNotes.DocumentCore;

/// <summary>
/// C2-B: geometric handle edits for recognized ink only. Never reads or changes
/// Samsung data. All edits create a new stroke and retain original sketch data.
/// Ambiguous / noncanonical layouts are rejected rather than silently reshaped.
/// </summary>
public static class GeometryPrecisionEditing
{
    public sealed record Control(string Key, double X, double Y, string Label);
    private readonly record struct V(double X, double Y)
    {
        public static V operator +(V a, V b) => new(a.X + b.X, a.Y + b.Y);
        public static V operator -(V a, V b) => new(a.X - b.X, a.Y - b.Y);
        public static V operator *(V a, double s) => new(a.X * s, a.Y * s);
    }
    private const double MinimumExtent = 12;
    private static double Dot(V a, V b) => a.X * b.X + a.Y * b.Y;
    private static double Cross(V a, V b) => a.X * b.Y - a.Y * b.X;
    private static double Length(V p) => Math.Sqrt(Dot(p, p));
    private static V Unit(V p)
    {
        double l = Length(p);
        // An ellipse or diamond can legally have a 6-unit half-axis. The former
        // 12-unit guard here rejected every subsequent drag after a valid shrink
        // into the 6..12 range, including attempts to grow the shape back.
        if (l < MinimumExtent / 2 || !double.IsFinite(l))
            throw new ArgumentException("Degenerate geometry axis.");
        return p * (1 / l);
    }
    private static V At(InkElement source, int index) => new(source.Samples[index].X, source.Samples[index].Y);
    private static void CheckPoint(V p)
    {
        if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) throw new ArgumentException("Nonfinite geometry coordinate.");
    }
    private static bool Same(V a, V b) => Length(a - b) < 0.01;

    /// <summary>For a single fitted ink object, return supported exact controls.</summary>
    public static IReadOnlyList<Control> GetControls(InkElement source)
    {
        Validate(source);
        var result = new List<Control>();
        void Add(string key, V p, string label) => result.Add(new Control(key, p.X, p.Y, label));
        switch (source.GeometryKind)
        {
            case "triangle":
                for (int i = 0; i < 3; i++) Add($"v{i}", At(source, i), $"三角形頂點 {i + 1}");
                break;
            case "rectangle":
            {
                // Top-left, top-right, bottom-right, bottom-left, then closure.
                V a = At(source, 0), b = At(source, 1), c = At(source, 2), d = At(source, 3);
                Add("NW", a, "左上角"); Add("N", (a + b) * .5, "上邊"); Add("NE", b, "右上角");
                Add("E", (b + c) * .5, "右邊"); Add("SE", c, "右下角"); Add("S", (c + d) * .5, "下邊");
                Add("SW", d, "左下角"); Add("W", (d + a) * .5, "左邊");
                break;
            }
            case "diamond":
                for (int i = 0; i < 4; i++) Add($"v{i}", At(source, i), new[] { "上", "右", "下", "左" }[i] + "頂點");
                break;
            case "ellipse":
                Add("E", At(source, 0), "橢圓右軸"); Add("S", At(source, 16), "橢圓下軸");
                Add("W", At(source, 32), "橢圓左軸"); Add("N", At(source, 48), "橢圓上軸");
                break;
        }
        return result;
    }

    public static InkElement MoveControl(InkElement source, string key, double x, double y,
        double pageWidth, double pageHeight, bool keepRatio = false)
    {
        Validate(source);
        if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("Control key is required.", nameof(key));
        if (!double.IsFinite(pageWidth) || !double.IsFinite(pageHeight) || pageWidth <= 0 || pageHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(pageWidth));
        V mouse = new(x, y);
        CheckPoint(mouse);
        // Reject, do not clamp: a rejected drag leaves all points and pressure unchanged.
        if (x < 0 || x > pageWidth || y < 0 || y > pageHeight)
            throw new ArgumentException("Control is outside the page.");
        IReadOnlyList<V> vertices = source.GeometryKind switch
        {
            "triangle" => MoveTriangle(source, key, mouse),
            "rectangle" => MoveRectangle(source, key, mouse, keepRatio),
            "diamond" => MoveDiamond(source, key, mouse, keepRatio),
            "ellipse" => MoveEllipse(source, key, mouse, keepRatio),
            _ => throw new ArgumentException("Unsupported shape type.")
        };
        foreach (V p in vertices)
        {
            CheckPoint(p);
            if (p.X < -0.001 || p.Y < -0.001 || p.X > pageWidth + 0.001 || p.Y > pageHeight + 0.001)
                throw new ArgumentException("Edited shape would leave the page.");
        }
        // Keep pressure samples at corresponding indices and preserve identity / group / sketch.
        var copy = new InkElement
        {
            Id = source.Id, GroupId = source.GroupId, GeometryKind = source.GeometryKind,
            PenStyle = source.PenStyle, Color = source.Color, Opacity = source.Opacity,
            Thickness = source.Thickness, RotationDegrees = source.RotationDegrees,
            OriginalSamples = source.OriginalSamples?.Select(p => new InkSample { X=p.X, Y=p.Y, Pressure=p.Pressure }).ToList(),
            Samples = vertices.Select((p, i) => new InkSample
            {
                X = p.X, Y = p.Y, Pressure = source.Samples[i].Pressure
            }).ToList()
        };
        copy.X = vertices.Min(p => p.X);
        copy.Y = vertices.Min(p => p.Y);
        copy.Width = vertices.Max(p => p.X) - copy.X;
        copy.Height = vertices.Max(p => p.Y) - copy.Y;
        return copy;
    }

    private static void Validate(InkElement source)
    {
        ArgumentNullException.ThrowIfNull(source);
        int expected = source.GeometryKind switch
        {
            "triangle" => 4, "rectangle" => 5, "diamond" => 5, "ellipse" => 65,
            _ => throw new ArgumentException("Only calibrated triangle / rectangle / diamond / ellipse is supported.")
        };
        if (source.Samples is null || source.Samples.Count != expected ||
            source.Samples.Any(p => p is null || !double.IsFinite(p.X) || !double.IsFinite(p.Y) ||
                !double.IsFinite(p.Pressure) || p.Pressure < 0 || p.Pressure > 1))
            throw new ArgumentException("Invalid geometric stroke topology.");
        if (!Same(At(source,0), At(source,expected-1)))
            throw new ArgumentException("Geometric stroke is not closed.");
        switch (source.GeometryKind)
        {
            case "triangle":
                if (Math.Abs(Cross(At(source,1)-At(source,0),At(source,2)-At(source,0))) < 120)
                    throw new ArgumentException("Triangle area is too small.");
                break;
            case "rectangle":
            {
                V a = At(source,0), b = At(source,1), c = At(source,2), d = At(source,3);
                V u = b-a, v = d-a;
                if (Length(u) < MinimumExtent || Length(v) < MinimumExtent ||
                    Math.Abs(Dot(u,v)) / (Length(u)*Length(v)) > .015 || Length(c-(b+v)) > 1.5)
                    throw new ArgumentException("Rectangle is not a canonical orthogonal quadrilateral.");
                break;
            }
            case "diamond":
            {
                V a = At(source,0), b = At(source,1), c = At(source,2), d = At(source,3);
                V center = (a+c)*.5;
                if (Length(center-(b+d)*.5) > 1.5 || Length(a-center) < 6 || Length(b-center) < 6 ||
                    Math.Abs(Dot(a-center,b-center))/(Length(a-center)*Length(b-center)) > .015)
                    throw new ArgumentException("Diamond is not symmetric.");
                break;
            }
            case "ellipse":
            {
                V right=At(source,0), down=At(source,16), left=At(source,32), up=At(source,48);
                V center=(right+left)*.5;
                V axisA=right-center, axisB=down-center;
                if (Length(center-(down+up)*.5)>1.5 || Length(axisA)<6 || Length(axisB)<6 ||
                    Math.Abs(Dot(axisA,axisB))/(Length(axisA)*Length(axisB))>.015)
                    throw new ArgumentException("Ellipse axes are not perpendicular.");
                break;
            }
        }
    }

    private static IReadOnlyList<V> MoveTriangle(InkElement s, string key, V point)
    {
        if (key.Length != 2 || key[0] != 'v' || key[1] < '0' || key[1] > '2')
            throw new ArgumentException("Unknown triangle control.");
        var p = Enumerable.Range(0,3).Select(i => At(s,i)).ToArray();
        p[key[1]-'0'] = point;
        if (Math.Abs(Cross(p[1]-p[0],p[2]-p[0])) < 120) throw new ArgumentException("Triangle collapsed.");
        return new[] { p[0],p[1],p[2],p[0] };
    }

    private static IReadOnlyList<V> MoveRectangle(InkElement s, string key, V point, bool keepRatio)
    {
        V origin=At(s,0), across=At(s,1)-origin, down=At(s,3)-origin;
        double width=Length(across), height=Length(down);
        V u=Unit(across), v=Unit(down), move=point-origin;
        double localX=Dot(move,u), localY=Dot(move,v);
        double left=0, top=0, right=width, bottom=height;
        bool moveLeft=key is "NW" or "W" or "SW", moveRight=key is "NE" or "E" or "SE";
        bool moveTop=key is "NW" or "N" or "NE", moveBottom=key is "SW" or "S" or "SE";
        if (!moveLeft && !moveRight && !moveTop && !moveBottom) throw new ArgumentException("Unknown rectangle control.");
        if (moveLeft) left=localX;
        if (moveRight) right=localX;
        if (moveTop) top=localY;
        if (moveBottom) bottom=localY;
        double nextWidth=right-left, nextHeight=bottom-top;
        if (nextWidth < MinimumExtent || nextHeight < MinimumExtent) throw new ArgumentException("Rectangle too small or inverted.");
        if (keepRatio && (moveLeft || moveRight) && (moveTop || moveBottom))
        {
            double factorX=nextWidth/width, factorY=nextHeight/height;
            if (Math.Abs(factorX-1)>=Math.Abs(factorY-1))
            {
                nextHeight=height*factorX;
                if (moveTop) top=bottom-nextHeight; else bottom=top+nextHeight;
            }
            else
            {
                nextWidth=width*factorY;
                if (moveLeft) left=right-nextWidth; else right=left+nextWidth;
            }
        }
        if (right-left < MinimumExtent || bottom-top < MinimumExtent)
            throw new ArgumentException("Aspect-preserving resize is too small.");
        V a=origin + u*left + v*top;
        V b=origin + u*right + v*top;
        V c=origin + u*right + v*bottom;
        V d=origin + u*left + v*bottom;
        return new[] { a,b,c,d,a };
    }

    private static IReadOnlyList<V> MoveDiamond(InkElement s, string key, V point, bool keepRatio)
    {
        if (key is not ("v0" or "v1" or "v2" or "v3")) throw new ArgumentException("Unknown diamond control.");
        V center=(At(s,0)+At(s,2))*.5;
        V top=At(s,0)-center, right=At(s,1)-center;
        double halfH=Length(top), halfW=Length(right);
        V u=Unit(right), v=Unit(top);
        int index=key[1]-'0';
        double newH=halfH, newW=halfW;
        if (index is 0 or 2)
        {
            newH=Dot(point-center,v)*(index==0 ? 1 : -1);
            if (newH < MinimumExtent / 2) throw new ArgumentException("Diamond height too small.");
            if (keepRatio) newW=halfW*newH/halfH;
        }
        else
        {
            newW=Dot(point-center,u)*(index==1 ? 1 : -1);
            if (newW < MinimumExtent / 2) throw new ArgumentException("Diamond width too small.");
            if (keepRatio) newH=halfH*newW/halfW;
        }
        if (newH < MinimumExtent/2 || newW < MinimumExtent/2)
            throw new ArgumentException("Diamond radius is too small.");
        return new[] { center+v*newH,center+u*newW,center-v*newH,center-u*newW,center+v*newH };
    }

    private static IReadOnlyList<V> MoveEllipse(InkElement s, string key, V point, bool keepRatio)
    {
        if (key is not ("E" or "W" or "N" or "S")) throw new ArgumentException("Unknown ellipse control.");
        V center=(At(s,0)+At(s,32))*.5;
        V rxVector=At(s,0)-center, ryVector=At(s,16)-center;
        double rx=Length(rxVector), ry=Length(ryVector);
        V u=Unit(rxVector), v=Unit(ryVector);
        double nextRx=rx,nextRy=ry;
        if (key is "E" or "W")
        {
            nextRx=Dot(point-center,u)*(key=="E" ? 1 : -1);
            if (nextRx < MinimumExtent / 2) throw new ArgumentException("Ellipse is too narrow.");
            if (keepRatio) nextRy=ry*nextRx/rx;
        }
        else
        {
            nextRy=Dot(point-center,v)*(key=="S" ? 1 : -1);
            if (nextRy < MinimumExtent / 2) throw new ArgumentException("Ellipse is too flat.");
            if (keepRatio) nextRx=rx*nextRy/ry;
        }
        if (nextRx < MinimumExtent/2 || nextRy < MinimumExtent/2)
            throw new ArgumentException("Ellipse radius is too small.");
        return Enumerable.Range(0,65).Select(i =>
        {
            double t=2*Math.PI*i/64;
            return center+u*(nextRx*Math.Cos(t))+v*(nextRy*Math.Sin(t));
        }).ToArray();
    }
}
