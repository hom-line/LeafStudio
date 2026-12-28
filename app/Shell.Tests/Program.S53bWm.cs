using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Notes.Engine;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S5.3b (user 2026-11-30, U10 A): tests/test_wm_plan_a5.py (DSP objects -> the engine's review-apply
/// changes) ported to Leaf's C# (Dsp.Collection WmPlan / WmMessages), same inputs and the same checks. The Python
/// dsp_core.wm_plan left the repository; each row is in _handoff/S5_3B_PYTHON_MAP.json (leaf_test).</summary>
internal static partial class Program
{
    private const double WmW53b = 400.0, WmH53b = 500.0;

    /// <summary>Annotation.new: a fresh 32-hex id on page "p", every other field the PageObject default.</summary>
    private static PageObject Obj53b(string kind = "shape", string shape = "rect", string path = "", double x = 0.5, double y = 0.5,
        double w = 0.32, double h = 0.18, int angle = 0, string stroke = "#000000", string fill = "", int opacity = 100,
        IReadOnlyList<ObjectPoint>? points = null, string brush = "pen", string text = "", int fontSize = 20,
        string textColor = "#000000", string background = "") =>
        new(Guid.NewGuid().ToString("N"), "p", kind, shape, path, x, y, w, h, angle, stroke, fill, Opacity: opacity, Points: points,
            Brush: brush, Text: text, FontSize: fontSize, TextColor: textColor, Background: background);

    private static IReadOnlyList<ObjectPoint> Pts53b(params (double X, double Y)[] points) => points.Select(p => new ObjectPoint(p.X, p.Y)).ToList();

    private static double D53b(JsonNode? n) => double.Parse(n!.ToJsonString(), CultureInfo.InvariantCulture);

    /// <summary>test_wm_plan_a5.check_policy: the engine's AnnotationPolicy.Check on one spec.</summary>
    private static void Policy53b(JsonNode spec, string what)
    {
        True(Regex.IsMatch((string)spec["Id"]!, "^[0-9a-f]{32}$"), what + " Id " + spec["Id"]);
        True(new[] { "Text", "Highlight", "Underline", "StrikeOut", "FreeText", "Ink", "Square", "Circle", "Stamp" }.Contains((string)spec["Subtype"]!), what + " Subtype");
        var r = spec["Rect"]!;
        double rx = D53b(r["X"]), ry = D53b(r["Y"]), rw = D53b(r["Width"]), rh = D53b(r["Height"]);
        True(rw >= 2 && rh >= 2, what + " Rect at least 2 x 2");
        True(rx >= 0 && ry >= 0, what + " Rect inside the page (origin)");
        True(rx + rw <= WmW53b + .001 && ry + rh <= WmH53b + .001, what + " Rect inside the page");
        double border = D53b(spec["Border"]);
        True(border is >= .25 and <= 20, what + " Border " + border);
        double fontSize = D53b(spec["FontSize"]);
        True(fontSize is >= 6 and <= 100, what + " FontSize " + fontSize);
        double opacity = D53b(spec["Opacity"]);
        True(opacity is > 0 and <= 1, what + " Opacity " + opacity);
        True(Regex.IsMatch((string)spec["Color"]!, "^[0-9A-F]{6}$"), what + " Color " + spec["Color"]);
        True(((string)spec["Content"]!).Length <= 2048, what + " Content length");
        if ((string)spec["Subtype"]! == "Ink")
        {
            var ink = spec["Ink"]!.AsArray();
            True(ink.Count is >= 1 and <= 32, what + " Ink strokes " + ink.Count);
            True(ink.Sum(s => s!.AsArray().Count) <= 8192, what + " Ink numbers");
            double b = border / 2;
            foreach (var stroke in ink)
            {
                var s = stroke!.AsArray().Select(D53b).ToArray();
                True(s.Length >= 4, what + " stroke of at least two points");
                for (int i = 0; i + 1 < s.Length; i += 2)
                {
                    True(rx + b <= s[i] && s[i] <= rx + rw - b, $"{what} ink x {s[i]} in {r.ToJsonString()}");
                    True(ry + b <= s[i + 1] && s[i + 1] <= ry + rh - b, $"{what} ink y {s[i + 1]} in {r.ToJsonString()}");
                }
            }
        }
        if (spec["Fill"] is not null)
            True(new[] { "Square", "Circle", "FreeText", "Stamp" }.Contains((string)spec["Subtype"]!), what + " Fill only on fillable subtypes");
    }

    /// <summary>test_wm_plan_a5.Mapping.one: exactly one Upsert, nothing refused, the policy holds, the author kept.</summary>
    private static (JsonNode Spec, IReadOnlyDictionary<string, WmPicture> Pictures) One53b(PageObject a, string what)
    {
        var made = WmPlan.AnnotationChanges([a], 0, WmW53b, WmH53b, "Tester");
        Eq(0, made.Refused.Count, what + " nothing refused");
        Eq(1, made.Changes.Count, what + " one change");
        var spec = made.Changes[0]!["Spec"]!;
        Policy53b(spec, what);
        Eq("Upsert", (string)made.Changes[0]!["Action"]!, what + " Upsert");
        Eq("Tester", (string)spec["Author"]!, what + " author");
        return (spec, made.Pictures);
    }

    private static string Why53b(WmChanges made) => string.Join(",", made.Refused.Select(r => r.Why));

    /// <summary>T307: tests/test_wm_plan_a5.py (text, shapes, ink, refusals, D52 covers, rotated pages, messages).</summary>
    private static void T307WmPlan()
    {
        // test_ascii_text_is_helvetica_freetext
        {
            var a = Obj53b("text", text: "Hello PDF notes", x: .5, y: .2, w: .6, h: .1, fontSize: 20, textColor: "#1976d2");
            var (spec, pictures) = One53b(a, "ASCII text");
            Eq("FreeText", (string)spec["Subtype"]!, "FreeText");
            Eq("Hello PDF notes", (string)spec["Content"]!, "Content");
            Eq("1976D2", (string)spec["Color"]!, "Color");
            Eq(0, pictures.Count, "no picture");
            Eq(a.Id, (string)spec["Id"]!, "the object's id");
            var r = spec["Rect"]!;
            Near((.5 - .3) * WmW53b, D53b(r["X"]), 2, "Rect X");
            Near((.2 - .05) * WmH53b, D53b(r["Y"]), 2, "Rect Y");
            True(WmPlan.HelveticaFit((string)spec["Content"]!, D53b(spec["FontSize"]), D53b(r["Width"]), D53b(r["Height"])) is not null, "fits in Helvetica");
        }

        // test_cjk_text_is_a_picture_with_the_text_in_content
        {
            var (spec, pictures) = One53b(Obj53b("text", text: "中文註解 𠮟", x: .5, y: .3, w: .5, h: .1, fontSize: 24, textColor: "#e53935"), "CJK text");
            Eq("FreeText", (string)spec["Subtype"]!, "CJK FreeText");
            Eq("中文註解 𠮟", (string)spec["Content"]!, "CJK Content");
            True(pictures.ContainsKey((string)spec["Id"]!), "CJK picture");
            var pic = pictures[(string)spec["Id"]!];
            Eq(pic.Width * pic.Height * 4, pic.Bgra.Length, "picture bytes");
            int drawn = 0;
            for (int i = 3; i < pic.Bgra.Length; i += 4) if (pic.Bgra[i] > 0) drawn++;
            True(drawn > 50, "drawn pixels " + drawn);
        }

        // test_rotated_ascii_text_is_a_picture
        {
            var (spec, pictures) = One53b(Obj53b("text", text: "ROTATED", x: .5, y: .5, w: .4, h: .1, angle: 30), "rotated text");
            True(pictures.ContainsKey((string)spec["Id"]!), "rotated text is a picture");
        }

        // test_text_that_cannot_fit_in_helvetica_falls_back_to_a_picture
        {
            var (spec, pictures) = One53b(Obj53b("text", text: new string('x', 400), x: .5, y: .5, w: .3, h: .04, fontSize: 40), "long text");
            True(pictures.ContainsKey((string)spec["Id"]!), "text that cannot fit is a picture");
        }

        // test_shapes
        {
            var (rect, _) = One53b(Obj53b(shape: "rect", x: .5, y: .5, w: .2, h: .1, stroke: "#000000", fill: "#bbdefb", opacity: 60), "rect");
            Eq(("Square", "BBDEFB"), ((string)rect["Subtype"]!, (string)rect["Fill"]!), "rect: Square with fill");
            var (circ, _) = One53b(Obj53b(shape: "circle", x: .5, y: .5, w: .2, h: .1), "circle");
            Eq("Circle", (string)circ["Subtype"]!, "circle: Circle");
            Near(D53b(circ["Rect"]!["Width"]), D53b(circ["Rect"]!["Height"]), 2, "circle is round");
            foreach (string shape in new[] { "triangle", "diamond", "arrow", "line" })
            {
                var (s, _) = One53b(Obj53b(shape: shape, x: .5, y: .5, w: .2, h: .1, points: Pts53b((0, 0), (1, 1))), shape);
                Eq("Ink", (string)s["Subtype"]!, shape + ": Ink");
            }
            var (rot, _) = One53b(Obj53b(shape: "rect", x: .5, y: .5, w: .2, h: .1, angle: 45), "rotated rect");
            Eq("Ink", (string)rot["Subtype"]!, "rotated rect: Ink");
            Eq(10, rot["Ink"]![0]!.AsArray().Count, "closed outline: 5 points");
        }

        // test_ink_brushes
        {
            var pts = Pts53b(Enumerable.Range(0, 51).Select(i => (i / 50.0, (i % 7) / 7.0)).ToArray());
            foreach (string brush in new[] { "pen", "pencil", "highlighter" })
            {
                var (s, _) = One53b(Obj53b("ink", brush: brush, x: .4, y: .4, w: .3, h: .2, points: pts, opacity: 50), brush);
                Eq("Ink", (string)s["Subtype"]!, brush + ": Ink");
                Near(.5, D53b(s["Opacity"]), 7, brush + " opacity");
            }
            var big = Pts53b(Enumerable.Range(0, 6000).Select(i => ((i % 1000) / 1000.0, (i % 37) / 37.0)).ToArray());
            var (bs, _) = One53b(Obj53b("ink", x: .5, y: .5, w: .8, h: .8, points: big), "big ink");
            True(bs["Ink"]!.AsArray().Sum(x => x!.AsArray().Count) <= 8192, "big ink thinned");
        }

        // test_objects_that_would_hide_content_are_refused
        {
            var made = WmPlan.AnnotationChanges([Obj53b("mosaic", x: .5, y: .5, w: .2, h: .2), Obj53b("ink", brush: "mosaic", points: Pts53b((0, 0), (1, 1))),
                Obj53b(shape: "rect", fill: "#ffffff", opacity: 100), Obj53b("text", text: "cover", background: "#ffffff"), Obj53b("image", path: "x.png")],
                0, WmW53b, WmH53b);
            Eq(0, made.Changes.Count, "nothing written");
            Eq("mosaic,mosaic,cover,background,image", Why53b(made), "refusals");
        }

        // test_d52_every_opaque_filled_shape_is_a_cover
        {
            var opaque = new[] { ("rect", "#FEFEFE", 100), ("rect", "#000000", 100), ("ellipse", "#e53935", 95), ("triangle", "#ffffff", 100), ("rect", "#123456", 99) }
                .Select(o => Obj53b(shape: o.Item1, fill: o.Item2, opacity: o.Item3)).ToList();
            var made = WmPlan.AnnotationChanges(opaque, 0, WmW53b, WmH53b);
            Eq((0, "cover,cover,cover,cover,cover"), (made.Changes.Count, Why53b(made)), "opaque fills are covers");
            var light = new[] { Obj53b(shape: "rect", fill: "#000000", opacity: 94), Obj53b(shape: "ellipse", fill: "#ffffff", opacity: 50),
                Obj53b(shape: "rect", opacity: 100), Obj53b(shape: "line", fill: "#000000", opacity: 100, points: Pts53b((0, 0), (1, 1))) };
            made = WmPlan.AnnotationChanges(light, 0, WmW53b, WmH53b);
            Eq((4, 0), (made.Changes.Count, made.Refused.Count), "translucent, unfilled and lines are written");
        }

        // test_filled_outline_shapes_are_refused_not_emptied
        {
            var made = WmPlan.AnnotationChanges([Obj53b(shape: "triangle", fill: "#bbdefb", opacity: 60, points: Pts53b((0, 1), (.5, 0), (1, 1))),
                Obj53b(shape: "diamond", fill: "#bbdefb", opacity: 60), Obj53b(shape: "rect", fill: "#bbdefb", opacity: 60, angle: 30)], 0, WmW53b, WmH53b);
            Eq((0, "filled-shape,filled-shape,filled-shape"), (made.Changes.Count, Why53b(made)), "filled outlines refused");
            True(WmMessages.RefusedName("filled-shape").Contains("不能填色", StringComparison.Ordinal), "the refusal says it cannot be filled");
            var ok = WmPlan.AnnotationChanges([Obj53b(shape: "triangle", opacity: 100, points: Pts53b((0, 1), (.5, 0), (1, 1)))], 0, WmW53b, WmH53b);
            Eq(("Ink", 0), ((string)ok.Changes[0]!["Spec"]!["Subtype"]!, ok.Refused.Count), "an unfilled triangle is Ink");
            var ok2 = WmPlan.AnnotationChanges([Obj53b(shape: "rect", fill: "#ffffff", opacity: 60)], 0, WmW53b, WmH53b);
            Eq((1, 0), (ok2.Changes.Count, ok2.Refused.Count), "a light translucent fill is a normal shape");
        }

        // test_rotated_pages_are_not_supported
        True(WmPlan.PageSupported(new PdfPageSize(1, 2, 0)), "rotation 0 supported");
        True(!WmPlan.PageSupported(new PdfPageSize(1, 2, 90)), "rotation 90 not supported");

        // test_messages
        True(WmMessages.Message("SOURCE_SIGNED").Contains("簽章", StringComparison.Ordinal), "SOURCE_SIGNED");
        True(WmMessages.Message("WM_32_PAGE_LIMIT").Contains("32 頁", StringComparison.Ordinal), "WM_32_PAGE_LIMIT");
        Eq("SOMETHING_NEW", WmMessages.Message("SOMETHING_NEW"), "unknown code shown as it is");
        True(WmMessages.Message("REVIEW_ACROFORM_NOT_SUPPORTED_YET").Contains("表單", StringComparison.Ordinal), "forms");
    }
}
