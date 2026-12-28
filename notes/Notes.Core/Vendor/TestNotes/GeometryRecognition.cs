using System;
using System.Collections.Generic;
using System.Linq;

namespace TestNotes.DocumentCore;

/// <summary>
/// Original, deterministic geometric stroke helper. Input is existing freehand samples;
/// output is a polyline fitted to a simple template. No third-party code or ML is used.
/// Recognition is intentionally conservative: uncertain strokes must remain freehand.
/// </summary>
public static class GeometryRecognition
{
    public static readonly string[] Kinds = { "line", "rectangle", "ellipse", "triangle", "diamond", "arrow" };
    public sealed record Result(string Kind, List<InkSample> Samples, string Hint);
    private readonly record struct V(double X, double Y);
    private static double Dist(V a,V b) => Math.Sqrt((a.X-b.X)*(a.X-b.X)+(a.Y-b.Y)*(a.Y-b.Y));
    private static InkSample Make(V v,double pressure) => new() { X=v.X, Y=v.Y, Pressure=pressure };

    public static Result? TryFit(IReadOnlyList<InkSample> samples, string requestedKind = "auto")
    {
        if (samples is null || samples.Count < 3 || samples.Count > 100000 ||
            !samples.All(p => p is not null && double.IsFinite(p.X) && double.IsFinite(p.Y) &&
                double.IsFinite(p.Pressure) && p.Pressure >= 0 && p.Pressure <= 1)) return null;
        if (requestedKind != "auto" && !Kinds.Contains(requestedKind, StringComparer.Ordinal)) return null;
        var pts = samples.Select(s => new V(s.X,s.Y)).ToList();
        double minX=pts.Min(p=>p.X), maxX=pts.Max(p=>p.X), minY=pts.Min(p=>p.Y), maxY=pts.Max(p=>p.Y);
        double w=maxX-minX, h=maxY-minY, diag=Math.Sqrt(w*w+h*h);
        if (diag < 28) return null;
        double arc=0;
        for (int i=1;i<pts.Count;i++)arc+=Dist(pts[i-1],pts[i]);
        if (arc < 28 || arc > 200000) return null;
        var start=pts[0]; var end=pts[^1];
        double chord=Dist(start,end);
        double meanPressure=Math.Clamp(samples.Average(p=>p.Pressure),0.05,1.0);
        // Hand-drawn contours rarely return to exactly the starting pixel.
        // Accept a modest endpoint gap only after checking the full contour shape.
        bool closed=chord<=Math.Max(22,0.28*diag);
        string kind=requestedKind;
        List<V>? detectedOutline=null;
        if (kind=="auto")
        {
            if (chord >= 28 && arc/chord < 1.36 &&
                MaxDistanceFromSegment(pts,start,end) <= Math.Max(11,chord*0.12))
                kind="line";
            else if (TryRecognizeArrow(pts,diag,arc,out var arrowOutline))
            {
                kind="arrow";
                detectedOutline=arrowOutline;
            }
            else if (closed && w>30 && h>30)
            {
                // Never force a doubtful / self-crossing scribble into a shape.
                // The quadratic guard is bounded to protect interactive latency.
                if (pts.Count > 1024 || HasProperSelfIntersection(pts)) return null;
                // A closed contour should wind around its center about once.
                // Reject double-loop spirals, which otherwise resemble ovals.
                double turns=Math.Abs(AngularTurns(pts,minX+w/2,minY+h/2));
                if (turns<0.73 || turns>1.32) return null;
                double radial=EllipseError(pts,minX,minY,w,h);
                var polygon=FindBestPolygon(pts,diag);
                // A strong polygon fit must be clearly superior to an oval fit;
                // otherwise prefer a smooth ellipse, never a guessed triangle.
                if (polygon is not null && polygon.Value.Score < 0.054 &&
                    polygon.Value.Score + 0.010 < radial * 0.38)
                {
                    kind=polygon.Value.Kind;
                    detectedOutline=polygon.Value.Outline;
                }
                // Strong polygons were already accepted above. A slender, genuine
                // ellipse can also have a low polygon approximation error, so
                // a fixed polygon-error cutoff alone must not veto a near-perfect
                // ellipse fit. Preserve the self-intersection / winding guards.
                else if (radial < 0.19 &&
                         (radial < 0.060 || polygon is null || polygon.Value.Score > 0.026))
                    kind="ellipse";
                else return null;
            }
            else return null;
        }
        if (kind is "rectangle" or "ellipse" or "triangle" or "diamond" && (w<20 || h<20)) return null;
        var outline = detectedOutline ?? new List<V>();
        string hint=kind switch { "line"=>"直線", "rectangle"=>"矩形", "ellipse"=>"橢圓", "triangle"=>"三角形", "diamond"=>"菱形", "arrow"=>"箭頭",_=>kind };
        if (detectedOutline is null) switch(kind)
        {
            case "line":
                if (chord<28) return null;
                double dx=end.X-start.X,dy=end.Y-start.Y;
                if (Math.Abs(dy)<=Math.Abs(dx)*Math.Tan(Math.PI/30)) { end=new V(end.X,start.Y);hint="直線 · 水平吸附"; }
                else if (Math.Abs(dx)<=Math.Abs(dy)*Math.Tan(Math.PI/30)) {end=new V(start.X,end.Y); hint="直線 · 垂直吸附";}
                outline.Add(start);outline.Add(end);break;
            case "arrow":
                if(chord<28)return null;
                var angle=Math.Atan2(end.Y-start.Y,end.X-start.X);
                double length=Math.Min(22,chord*0.27);
                var left = new V(end.X-length*Math.Cos(angle-Math.PI/6),end.Y-length*Math.Sin(angle-Math.PI/6));
                var right= new V(end.X-length*Math.Cos(angle+Math.PI/6),end.Y-length*Math.Sin(angle+Math.PI/6));
                outline.AddRange(new[]{start,end,left,end,right});break;
            case "rectangle":
                outline.AddRange(new[]{new V(minX,minY),new V(maxX,minY),new V(maxX,maxY),new V(minX,maxY),new V(minX,minY)});break;
            case "ellipse":
                for(int i=0;i<=64;i++)
                {
                    double a=2*Math.PI*i/64;
                    outline.Add(new V(minX+w/2+Math.Cos(a)*w/2,minY+h/2+Math.Sin(a)*h/2));
                }
                break;
            case "triangle":
                outline.AddRange(new[]{new V(minX+w/2,minY),new V(maxX,maxY),new V(minX,maxY),new V(minX+w/2,minY)});break;
            case "diamond":
                outline.AddRange(new[]{new V(minX+w/2,minY),new V(maxX,minY+h/2),new V(minX+w/2,maxY),new V(minX,minY+h/2),new V(minX+w/2,minY)});break;
        }
        // Keep the generated geometry inside the original stroke coordinate envelope.
        if(outline.Any(p=>Math.Abs(p.X)>100000 || Math.Abs(p.Y)>100000))return null;
        return new Result(kind,outline.Select(p=>Make(p,meanPressure)).ToList(),hint);
    }


    private readonly record struct PolygonFit(string Kind, double Score, List<V> Outline);

    // Compare whole single-stroke contours, rather than only their bounding box.
    // Rotations in 15-degree steps allow tilted rectangles/triangles/diamonds.
    // No classification is accepted based merely on corner proximity.
    private static PolygonFit? FindBestPolygon(IReadOnlyList<V> points, double diag)
    {
        PolygonFit? best=null;
        foreach (string kind in new[] { "rectangle", "triangle", "diamond" })
        {
            for (int step=0;step<24;step++)
            {
                double angle=step*Math.PI/12;
                double c=Math.Cos(angle), sn=Math.Sin(angle);
                var rotated=points.Select(p=>new V(p.X*c-p.Y*sn,p.X*sn+p.Y*c)).ToList();
                double x=rotated.Min(p=>p.X),y=rotated.Min(p=>p.Y);
                double w=rotated.Max(p=>p.X)-x,h=rotated.Max(p=>p.Y)-y;
                if (w<24 || h<24 || Math.Min(w,h)/Math.Max(w,h)<0.18)continue;
                var template=kind switch
                {
                    "rectangle"=>new List<V>{new(x,y),new(x+w,y),new(x+w,y+h),new(x,y+h),new(x,y)},
                    "triangle"=>new List<V>{new(x+w/2,y),new(x+w,y+h),new(x,y+h),new(x+w/2,y)},
                    _=>new List<V>{new(x+w/2,y),new(x+w,y+h/2),new(x+w/2,y+h),new(x,y+h/2),new(x+w/2,y)}
                };
                double error=rotated.Average(p => template.Zip(template.Skip(1),
                    (a,b)=>DistanceToSegment(p,a,b)).Min())/diag;
                // Require all corners to have nearby trace samples. Without this,
                // a partial curved stroke can incorrectly resemble a polygon.
                double worstCorner=template.Take(template.Count-1)
                    .Max(v=>rotated.Min(p=>Dist(p,v)))/diag;
                if (worstCorner>0.16)continue;
                // Reject extremely noisy contours even if their mean fits a template.
                double maxError=rotated.Max(p=>template.Zip(template.Skip(1),
                    (a,b)=>DistanceToSegment(p,a,b)).Min())/diag;
                if (maxError>0.15)continue;
                var outline=template.Select(p=>new V(p.X*c+p.Y*sn,-p.X*sn+p.Y*c)).ToList();
                if (best is null || error<best.Value.Score)
                    best=new PolygonFit(kind,error,outline);
            }
        }
        return best;
    }

    private static double DistanceToSegment(V p,V a,V b)
    {
        double dx=b.X-a.X,dy=b.Y-a.Y,len2=dx*dx+dy*dy;
        if(len2<1e-9)return Dist(p,a);
        double t=Math.Clamp(((p.X-a.X)*dx+(p.Y-a.Y)*dy)/len2,0,1);
        return Dist(p,new V(a.X+t*dx,a.Y+t*dy));
    }

    // Single-stroke arrow only: tail -> tip -> wing1 -> tip -> wing2.
    // Separate pen strokes are intentionally NOT joined automatically.
    private static bool TryRecognizeArrow(IReadOnlyList<V> points,double diag,double arc,out List<V> outline)
    {
        outline=new List<V>();
        if (points.Count<5 || points.Count>500 || arc<65)return false;
        V tail=points[0];
        int tipIndex=Enumerable.Range(1,points.Count-2)
            .MaxBy(i=>Dist(points[i],tail));
        V tip=points[tipIndex];
        double shaft=Dist(tail,tip);
        if(shaft<45 || tipIndex<1 || tipIndex>points.Count-4)return false;
        // Only the beginning may be a long shaft; later movements stay near tip.
        if(points.Skip(tipIndex+1).Any(p=>Dist(p,tip)>shaft*0.48))return false;
        int middleIndex=Enumerable.Range(tipIndex+1,points.Count-tipIndex-2)
            .MaxBy(i=>Dist(points[i],tip));
        V wing1=points[middleIndex],wing2=points[^1];
        double length1=Dist(wing1,tip),length2=Dist(wing2,tip);
        if(length1<shaft*0.10 || length2<shaft*0.10 ||
           length1>shaft*0.45 || length2>shaft*0.45)return false;
        if(points.Skip(middleIndex+1).Min(p=>Dist(p,tip))>shaft*0.15)return false;
        V a=new(wing1.X-tip.X,wing1.Y-tip.Y), b=new(wing2.X-tip.X,wing2.Y-tip.Y);
        double cosine=(a.X*b.X+a.Y*b.Y)/(length1*length2);
        if(cosine>0.75 || cosine< -0.70)return false;
        // Two wings should be behind the tip, not point forward.
        var backward=new V(tail.X-tip.X,tail.Y-tip.Y);
        if((a.X*backward.X+a.Y*backward.Y)<=0 ||
           (b.X*backward.X+b.Y*backward.Y)<=0)return false;
        outline.AddRange(new[]{tail,tip,wing1,tip,wing2});
        return true;
    }

    private static double AngularTurns(IReadOnlyList<V> points,double cx,double cy)
    {
        double total=0;
        double prev=Math.Atan2(points[0].Y-cy,points[0].X-cx);
        for(int i=1;i<points.Count;i++)
        {
            double current=Math.Atan2(points[i].Y-cy,points[i].X-cx);
            double diff=current-prev;
            while(diff>Math.PI)diff-=2*Math.PI;
            while(diff< -Math.PI)diff+=2*Math.PI;
            total+=diff;
            prev=current;
        }
        return total/(2*Math.PI);
    }

    private static double Cross(V a, V b, V p) =>
        (b.X-a.X)*(p.Y-a.Y) - (b.Y-a.Y)*(p.X-a.X);

    /// <summary>
    /// Detect proper intersections of nonadjacent polyline segments. Shared
    /// endpoints and ordinary closed outlines are not treated as crossings.
    /// This is used only for conservative automatic closed-shape recognition.
    /// </summary>
    private static bool HasProperSelfIntersection(IReadOnlyList<V> points)
    {
        for (int i=0; i<points.Count-1; i++)
        {
            V a=points[i], b=points[i+1];
            for (int j=i+2; j<points.Count-1; j++)
            {
                V c=points[j], d=points[j+1];
                // Open bounding-box interiors must overlap for a proper cross.
                if (Math.Max(Math.Min(a.X,b.X), Math.Min(c.X,d.X)) >=
                    Math.Min(Math.Max(a.X,b.X), Math.Max(c.X,d.X)) ||
                    Math.Max(Math.Min(a.Y,b.Y), Math.Min(c.Y,d.Y)) >=
                    Math.Min(Math.Max(a.Y,b.Y), Math.Max(c.Y,d.Y))) continue;
                double s1=Cross(a,b,c),s2=Cross(a,b,d);
                double t1=Cross(c,d,a),t2=Cross(c,d,b);
                if (((s1>0 && s2<0) || (s1<0 && s2>0)) &&
                    ((t1>0 && t2<0) || (t1<0 && t2>0))) return true;
            }
        }
        return false;
    }

    private static double MaxDistanceFromSegment(IEnumerable<V> points,V a,V b)
    {
        double dx=b.X-a.X,dy=b.Y-a.Y, len2=dx*dx+dy*dy;
        if(len2<1)return points.Max(p=>Dist(p,a));
        return points.Max(p =>
        {
            double t=Math.Clamp(((p.X-a.X)*dx+(p.Y-a.Y)*dy)/len2,0,1);
            return Dist(p,new V(a.X+t*dx,a.Y+t*dy));
        });
    }
    private static double EllipseError(IEnumerable<V> pts,double x,double y,double w,double h)
    {
        double cx=x+w/2,cy=y+h/2;
        return pts.Average(p=>Math.Abs(Math.Sqrt(Math.Pow((p.X-cx)/(w/2),2)+Math.Pow((p.Y-cy)/(h/2),2))-1));
    }
    private static double RectangleEdgeError(IEnumerable<V> pts,double x,double y,double w,double h)
    {
        return pts.Average(p=>Math.Min(Math.Min(Math.Abs(p.X-x),Math.Abs(p.X-(x+w)))/w,
                                      Math.Min(Math.Abs(p.Y-y),Math.Abs(p.Y-(y+h)))/h));
    }
}
