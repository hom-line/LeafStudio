using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using DuplexScanPDF.Collection;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.14a T119: smart ink's pure parts against the Tk version (spec `_handoff/S4_14_SMART_INK_SPEC_zh_TW.md`
/// 2.1 and 4, dispatch `_handoff/S4_14A_CODEX_DISPATCH_zh_TW.md`). Written by Claude before the implementation
/// (contract: app/Dsp.Collection/SmartInk.cs, Collection.InkGroups.cs, InkCalibration.cs, FormulaOps.cs). The implementing branch
/// does not change this file. The Tk answers come from tools/s414a_reference.py (Tk's own smart_ink, smart_ink_group,
/// smart_edit and formula_tools on fixed synthetic strokes; a few window methods' arithmetic copied there), run with
/// APPDATA, LOCALAPPDATA, TEMP and TMP inside its own throw-away folder (it refuses otherwise).</summary>
internal static partial class Program
{
    private static JsonObject? _ref414a;
    private const double Tol414a = 1e-9;

    /// <summary>tools/s414a_reference.py's answers (made once per run).</summary>
    private static JsonObject Ref414a()
    {
        if (_ref414a is not null) return _ref414a;
        string root = TkRef("s414a", root =>
        {
        string a = Path.Combine(root, "env", "appdata"), l = Path.Combine(root, "env", "local"), t = Path.Combine(root, "env", "temp");
        foreach (string d in new[] { a, l, t }) Directory.CreateDirectory(d);
        var psi = new ProcessStartInfo(Python()) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = TkRoot() };
        foreach (string arg in Py413b([Path.Combine(TkRoot(), "tools", "s414a_reference.py"), root])) psi.ArgumentList.Add(arg);
        Isolate413b(psi);
        psi.Environment["APPDATA"] = a;
        psi.Environment["LOCALAPPDATA"] = l;
        psi.Environment["TEMP"] = t;
        psi.Environment["TMP"] = t;
        psi.Environment["DS_REAL_APPDATA"] = a;
        using var p = Process.Start(psi)!;
        string o = p.StandardOutput.ReadToEndAsync().Result + p.StandardError.ReadToEnd();
        if (!p.WaitForExit(300_000)) { p.Kill(true); throw new TimeoutException("s414a_reference.py"); }
        True(p.ExitCode == 0, "tools/s414a_reference.py made the reference: " + o.Trim());
        });
        _ref414a = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "reference.json"), Encoding.UTF8))!.AsObject();
        return _ref414a;
    }

    // ------------------------------------------------------------------ JSON helpers
    private static double D414a(JsonNode? n) => n!.GetValue<double>();
    private static string? S414a(JsonNode? n) => n is null ? null : (string?)n;
    private static (double X, double Y) P414a(JsonNode n) => (D414a(n[0]), D414a(n[1]));
    private static List<(double X, double Y)> Pts414a(JsonNode? n) => n is JsonArray a ? a.Select(q => P414a(q!)).ToList() : [];
    private static (double, double, double, double) Box414a(JsonNode n) => (D414a(n[0]), D414a(n[1]), D414a(n[2]), D414a(n[3]));

    private static void Near414a(double want, double got, string what) =>
        True(Math.Abs(want - got) <= Tol414a * Math.Max(1, Math.Abs(want)), $"{what}: expected {want:R}, got {got:R}");

    private static void NearPts414a(IReadOnlyList<(double X, double Y)> want, IReadOnlyList<(double X, double Y)> got, string what)
    {
        Eq(want.Count, got.Count, what + " point count");
        for (int i = 0; i < want.Count; i++)
        {
            Near414a(want[i].X, got[i].X, $"{what} point {i} x");
            Near414a(want[i].Y, got[i].Y, $"{what} point {i} y");
        }
    }

    private static void NearBox414a(JsonNode want, (double L, double T, double R, double B) got, string what)
    {
        var w = Box414a(want);
        Near414a(w.Item1, got.L, what + " left");
        Near414a(w.Item2, got.T, what + " top");
        Near414a(w.Item3, got.R, what + " right");
        Near414a(w.Item4, got.B, what + " bottom");
    }

    /// <summary>An object from the reference's ann_json (Tk Annotation fields).</summary>
    private static PageObject Obj414a(JsonNode j)
    {
        IReadOnlyList<ObjectPoint>? points = j["points"] is JsonArray pa
            ? pa.Select(q => new ObjectPoint(D414a(q![0]), D414a(q[1]), q.AsArray().Count > 2 ? D414a(q[2]) : null,
                q.AsArray().Count > 3 ? (long)D414a(q[3]) : null)).ToArray()
            : null;
        return new PageObject((string)j["id"]!, (string)j["page"]!, (string)j["kind"]!,
            Shape: S414a(j["shape"]) ?? "rect", X: D414a(j["x"]), Y: D414a(j["y"]), W: D414a(j["w"]), H: D414a(j["h"]),
            Angle: j["angle"] is { } an ? (int)D414a(an) : 0, Stroke: (string)j["stroke"]!, StrokeWidth: D414a(j["stroke_width"]),
            Opacity: j["opacity"] is { } op ? (int)D414a(op) : 100, Points: points, Brush: (string)j["brush"]!,
            Text: S414a(j["text"]) ?? "", FontSize: j["font_size"] is { } fs ? (int)D414a(fs) : 20,
            TextColor: S414a(j["text_color"]) ?? "#000000", InkGroupId: S414a(j["group"]) ?? "",
            InkStartedMs: (long)D414a(j["started"]), InkFinishedMs: (long)D414a(j["finished"]));
    }

    private static StrokeEnvelope Env414a(JsonNode e) =>
        new((string)e[0]!, Box414a(e[1]!), (long)D414a(e[2]), (long)D414a(e[3]), (string)e[4]!, "");

    /// <summary>Tk's ValueError messages and review reasons, as FormulaError codes.</summary>
    private static string Code414a(string message) => message switch
    {
        "公式內容不能超過 512 字元" => "too_long",
        "請分別填寫分子與分母" => "fraction_missing",
        "分子、分母各不可超過 96 字元" => "fraction_long",
        "分子與分母不可包含換行" => "fraction_line",
        "模型結果無法安全顯示，請手動輸入或重新辨識。" => "unsafe",
        "筆跡有上下分數結構，但模型未辨識出完整分數；請使用「分數快速修正」。" => "fraction_incomplete",
        _ when message.StartsWith("請輸入數學公式文字或 LaTeX", StringComparison.Ordinal) => "invalid",
        _ => "UNKNOWN:" + message,
    };

    private static void Formula414a(JsonNode answer, string? value, FormulaError? error, string what)
    {
        if (answer["value"] is { } v) { Eq((string?)v, value, what + " value"); True(error is null, what + " has no error"); }
        else { True(value is null, what + " has no value"); Eq(Code414a((string)answer["error"]!), error?.Code, what + " error"); }
    }

    // ------------------------------------------------------------------ T119
    /// <summary>T119: every case of tools/s414a_reference.py gives the Tk answer: numbers within 1e-9 (relative above 1),
    /// words exactly; plus DocumentModel.Apply and the new PageObject fields.</summary>
    private static void T119SmartInkMatchesTk()
    {
        var r = Ref414a();
        int n = 0;

        foreach (var c in r["hold"]!.AsArray())
        {
            string what = $"recognize_hold {c!["name"]} on {c["page"]!.ToJsonString()}";
            var got = SmartInk.RecognizeHold(Pts414a(c["points"]), D414a(c["page"]![0]), D414a(c["page"]![1]));
            if (c["answer"] is not JsonObject a) { True(got is null, what + ": no candidate (Tk: None), got " + got?.Shape); n++; continue; }
            True(got is not null, what + ": Tk found " + a["shape"]);
            Eq((string)a["shape"]!, got!.Shape, what + " shape");
            NearPts414a(Pts414a(a["points"]), got.Points, what);
            NearBox414a(a["bounds"]!, got.Bounds, what);
            Near414a(D414a(a["score"]), got.Score, what + " score");
            n++;
        }
        foreach (var c in r["preview"]!.AsArray())
        {
            string what = $"preview_geometry {c!["shape"]} {c["bounds"]!.ToJsonString()}";
            NearPts414a(Pts414a(c["answer"]), SmartInk.PreviewGeometry((string)c["shape"]!, Box414a(c["bounds"]!)), what);
            n++;
        }
        foreach (var c in r["adjust"]!.AsArray())
        {
            var refEnd = c!["reference_end"] is JsonArray re ? P414a(re) : ((double X, double Y)?)null;
            var got = SmartInk.AdjustHeldLine(P414a(c["start"]!), P414a(c["cursor"]!), D414a(c["page"]![0]), D414a(c["page"]![1]),
                (bool)c["snap"]!, S414a(c["previous"]), (bool)c["shift"]!, refEnd, refEnd is not null);
            string what = $"adjust_held_line {c.ToJsonString()[..Math.Min(160, c.ToJsonString().Length)]}";
            var a = c["answer"]!;
            Near414a(D414a(a["end"]![0]), got.End.X, what + " end x");
            Near414a(D414a(a["end"]![1]), got.End.Y, what + " end y");
            Eq(S414a(a["axis"]), got.Axis, what + " axis");
            Near414a(D414a(a["angle"]), got.AngleDeg, what + " angle");
            n++;
        }
        var pen = BrushSettings.Default("pen");
        foreach (var c in r["hold_commit"]!.AsArray())
        {
            var hold = r["hold"]!.AsArray().First(h => (string)h!["name"]! == (string)c!["name"]! && h["page"]!.ToJsonString() == c["page"]!.ToJsonString())!;
            var a = hold["answer"]!;
            var cand = new HoldCandidate((string)a["shape"]!, Pts414a(a["points"]), Box414a(a["bounds"]!), D414a(a["score"]));
            var got = SmartInk.ShapeOf(cand, "h", "p1", pen);
            string what = $"_annot_smart_commit {c!["name"]} {c["page"]!.ToJsonString()}";
            if (c["answer"] is not JsonObject w) { True(got is null, what + ": too small, nothing made"); n++; continue; }
            True(got is not null, what + ": a shape");
            Eq($"shape|{w["shape"]}|#000000|3|100|p1", $"{got!.Kind}|{got.Shape}|{got.Stroke}|{got.StrokeWidth}|{got.Opacity}|{got.PageUid}", what);
            Near414a(D414a(w["x"]), got.X, what + " x");
            Near414a(D414a(w["y"]), got.Y, what + " y");
            Near414a(D414a(w["w"]), got.W, what + " w");
            Near414a(D414a(w["h"]), got.H, what + " h");
            n++;
        }

        foreach (var c in r["join"]!.AsArray())
        {
            bool got = Collection.InkGroups.ShouldJoin(Env414a(c!["previous"]!), Env414a(c["current"]!), P414a(c["page"]!), (int)D414a(c["pause"]));
            Eq((bool)c["answer"]!, got, $"should_join {c.ToJsonString()}");
            n++;
        }
        foreach (var c in r["reference_page"]!.AsArray())
        {
            var got = Collection.InkGroups.ReferencePageSize(D414a(c!["page"]![0]), D414a(c["page"]![1]));
            Near414a(D414a(c["answer"]![0]), got.Width, $"reference_page_size {c["page"]!.ToJsonString()} width");
            Near414a(D414a(c["answer"]![1]), got.Height, $"reference_page_size {c["page"]!.ToJsonString()} height");
            n++;
        }
        foreach (var c in r["group_box"]!.AsArray())
        {
            var got = Collection.InkGroups.GroupBox(c!["boxes"]!.AsArray().Select(b => new StrokeEnvelope("p", Box414a(b!), 0, 0, "pen", "")));
            if (c["answer"] is null) True(got is null, "group_box of nothing is None");
            else { True(got is not null, "group_box"); NearBox414a(c["answer"]!, got!.Value, "group_box"); }
            n++;
        }
        var doc = r["groups"]!["objects"]!.AsArray().Select(o => Obj414a(o!)).ToList();
        foreach (var c in r["groups"]!["answers"]!.AsArray())
        {
            var got = Collection.InkGroups.PageGroups(doc, S414a(c!["page"]));
            Eq(c["answer"]!.ToJsonString(), new JsonArray(got.Select(g => (JsonNode)new JsonArray(g.Select(o => (JsonNode)o.Id).ToArray())).ToArray()).ToJsonString(),
                $"page_handwriting_groups {c["page"]}");
            n++;
        }
        foreach (var c in r["split"]!.AsArray())
        {
            var got = Collection.InkGroups.Split(Enumerable.Range(0, (int)D414a(c!["n"])).ToList(), (int)D414a(c["count"]));
            Eq(c["answer"]?.ToJsonString() ?? "null", got is { } s ? $"[{s.First.Count},{s.Second.Count}]" : "null", $"split_strokes_at {c["n"]} {c["count"]}");
            n++;
        }
        foreach (var c in r["members"]!.AsArray())
        {
            var got = Collection.InkGroups.Members(doc, (string)c!["page"]!, c["selected"]!.AsArray().Select(s => (string)s!).ToList());
            Eq(c["answer"]!.ToJsonString(), new JsonArray(got.Select(o => (JsonNode)o.Id).ToArray()).ToJsonString(), $"_annot_ink_group_members {c["page"]} {c["selected"]!.ToJsonString()}");
            n++;
        }
        foreach (var c in r["navigate"]!.AsArray())
        {
            var got = Collection.InkGroups.Navigate(doc, (string)c!["page"]!, c["selected"]!.AsArray().Select(s => (string)s!).ToList(), (int)D414a(c["delta"]));
            Eq(c["answer"] is null ? (int?)null : (int)D414a(c["answer"]), got, $"_annot_group_navigate {c.ToJsonString()}");
            n++;
        }
        foreach (var c in r["text_place"]!.AsArray())
        {
            var got = Collection.InkGroups.TextPlacement(Box414a(c!["bounds"]!), (string)c["text"]!, (bool)c["replace"]!);
            string what = $"group text placement {c["bounds"]!.ToJsonString()} '{c["text"]}' replace {c["replace"]}";
            var a = c["answer"]!;
            Near414a(D414a(a[0]), got.X, what + " x");
            Near414a(D414a(a[1]), got.Y, what + " y");
            Near414a(D414a(a[2]), got.W, what + " w");
            Near414a(D414a(a[3]), got.H, what + " h");
            n++;
        }
        foreach (var c in r["preview_strokes"]!.AsArray())
        {
            var objs = c!["objects"]!.AsArray().Select(o => Obj414a(o!)).ToList();
            var got = Collection.InkGroups.Preview(objs, (int)D414a(c["size"]![0]), (int)D414a(c["size"]![1]), (int)D414a(c["padding"]));
            var want = c["answer"]!.AsArray();
            string what = $"image_of_strokes {c["size"]!.ToJsonString()} of {objs.Count}";
            Eq(want.Count, got.Count, what + " calls");
            for (int i = 0; i < want.Count; i++)
            {
                var w = want[i]!;
                string op = (string)w["op"]!;
                var xy = op == "line"
                    ? w["xy"]!.AsArray().Select(q => ((int)D414a(q![0]), (int)D414a(q[1]))).ToList()
                    : [((int)D414a(w["xy"]![0]), (int)D414a(w["xy"]![1])), ((int)D414a(w["xy"]![2]), (int)D414a(w["xy"]![3]))];
                Eq(op, got[i].Op, $"{what} call {i} op");
                Eq(string.Join(" ", xy), string.Join(" ", got[i].Points), $"{what} call {i} points");
                Eq((string)w["fill"]!, got[i].Color, $"{what} call {i} colour");
                if (op == "line") Eq((int)D414a(w["width"]), got[i].Width, $"{what} call {i} width");
                n++;
            }
        }

        foreach (var c in r["classify"]!.AsArray())
        {
            var got = InkCalibration.Classify(Pts414a(c!["points"]), D414a(c["page"]![0]), D414a(c["page"]![1]));
            string what = $"classify_stroke {c["name"]} {c["page"]!.ToJsonString()}";
            Eq((string)c["answer"]![0]!, got.Kind, what + " kind");
            Near414a(D414a(c["answer"]![1]), got.Confidence, what + " confidence");
            n++;
        }
        foreach (var c in r["fit"]!.AsArray())
        {
            var got = InkCalibration.Fit(Pts414a(c!["points"]), D414a(c["page"]![0]), D414a(c["page"]![1]), (string)c["method"]!);
            NearPts414a(Pts414a(c["answer"]), got, $"fit_stroke_segments {c["name"]} {c["page"]!.ToJsonString()} {c["method"]}");
            n++;
        }
        foreach (var c in r["calibrate"]!.AsArray())
        {
            var src = Obj414a(c!["object"]!);
            var (kind, got) = InkCalibration.Calibrate(src, (string)c["kind"]!, D414a(c["render"]![0]), D414a(c["render"]![1]),
                D414a(c["physical"]![0]), D414a(c["physical"]![1]));
            string what = $"_annot_calibrate {src.Id} {c["kind"]} {c["render"]!.ToJsonString()}";
            var a = c["answer"]!;
            Eq((string)a["kind"]!, kind, what + " kind used");
            if (a["object"] is not JsonObject w) { True(got is null, what + ": unchanged"); n++; continue; }
            True(got is not null, what + ": changed");
            Eq($"{src.Id}|{w["kind"]}|{w["brush"]}|{w["stroke"]}", $"{got!.Id}|{got.Kind}|{got.Brush}|{got.Stroke}", what + " fields");
            Near414a(D414a(w["x"]), got.X, what + " x");
            Near414a(D414a(w["y"]), got.Y, what + " y");
            Near414a(D414a(w["w"]), got.W, what + " w");
            Near414a(D414a(w["h"]), got.H, what + " h");
            if ((string)w["kind"]! == "shape")
            {
                Eq($"{w["shape"]}|{w["fill"]}|{w["stroke_style"]}", $"{got.Shape}|{got.Fill}|{got.StrokeStyle}", what + " shape fields");
                True(got.Points is null, what + ": a shape has no points");
            }
            else
            {
                NearPts414a(Pts414a(w["points"]), got.Points!.Select(q => (q.X, q.Y)).ToList(), what);
                True(got.Points!.All(q => q.Pressure is null && q.Time is null), what + ": no pressure kept (Tk keeps [x, y])");
            }
            n++;
        }

        foreach (var c in r["clean"]!.AsArray())
        {
            var (v, e) = FormulaOps.Clean((string)c!["text"]!);
            Formula414a(c["answer"]!, v, e, $"clean_formula {c["text"]!.ToJsonString()[..Math.Min(40, c["text"]!.ToJsonString().Length)]}");
            n++;
        }
        foreach (var c in r["likely"]!.AsArray())
        {
            Eq((bool)c!["answer"]!, FormulaOps.Likely((string)c["text"]!), $"formula_likely {c["text"]!.ToJsonString()[..Math.Min(40, c["text"]!.ToJsonString().Length)]}");
            n++;
        }
        foreach (var c in r["edit_parts"]!.AsArray())
        {
            var got = FormulaOps.EditParts((string)c!["text"]!);
            Eq(c["answer"]?.ToJsonString() ?? "null", got is { } g ? new JsonArray(g.Top, g.Bottom).ToJsonString() : "null", $"fraction_edit_parts {c["text"]!.ToJsonString()}");
            n++;
        }
        foreach (var c in r["build_fraction"]!.AsArray())
        {
            var (v, e) = FormulaOps.BuildFraction((string)c!["top"]!, (string)c["bottom"]!);
            Formula414a(c["answer"]!, v, e, $"build_fraction_formula {c["top"]!.ToJsonString()[..Math.Min(30, c["top"]!.ToJsonString().Length)]} / {c["bottom"]!.ToJsonString()}");
            n++;
        }
        foreach (var c in r["review"]!.AsArray())
        {
            var (v, reason) = FormulaOps.Review((string)c!["text"]!, (bool)c["fraction"]!);
            string what = $"review_formula_proposal {c["text"]!.ToJsonString()} fraction {c["fraction"]}";
            Eq((string)c["answer"]![0]!, v, what + " value");
            string wantReason = (string)c["answer"]![1]!;
            Eq(wantReason.Length == 0 ? null : Code414a(wantReason), reason?.Code, what + " reason");
            n++;
        }
        foreach (var c in r["fraction_parts"]!.AsArray())
        {
            var objs = c!["objects"]!.AsArray().Select(o => Obj414a(o!)).ToList();
            var got = FormulaOps.FractionParts(objs, D414a(c["page"]![0]), D414a(c["page"]![1]));
            string text = got is { } g
                ? new JsonArray(new JsonArray(g.Above.Select(o => (JsonNode)o.Id).ToArray()), g.Bar.Id, new JsonArray(g.Below.Select(o => (JsonNode)o.Id).ToArray())).ToJsonString()
                : "null";
            Eq(c["answer"]?.ToJsonString() ?? "null", text, $"fraction_parts_from_strokes {c["name"]} {c["page"]!.ToJsonString()}");
            n++;
        }
        var cl = r["cluster"]!["objects"]!.AsArray().Select(o => Obj414a(o!)).ToList();
        foreach (var c in r["cluster"]!["answers"]!.AsArray())
        {
            var got = FormulaOps.Cluster(cl, (string)c!["seed"]!);
            Eq(c["answer"]!.ToJsonString(), new JsonArray(got.Select(o => (JsonNode)o.Id).ToArray()).ToJsonString(), $"formula stroke cluster from {c["seed"]}");
            n++;
        }
        foreach (var c in r["formula_place"]!.AsArray())
        {
            var objs = c!["objects"]!.AsArray().Select(o => Obj414a(o!)).ToList();
            var got = FormulaOps.Placement(objs, (string)c["text"]!);
            string what = $"formula placement '{c["text"]}' over {objs.Count}";
            Near414a(D414a(c["answer"]![0]), got.X, what + " x");
            Near414a(D414a(c["answer"]![1]), got.Y, what + " y");
            Near414a(D414a(c["answer"]![2]), got.W, what + " w");
            Near414a(D414a(c["answer"]![3]), got.H, what + " h");
            n++;
        }
        foreach (var c in r["formula_layout"]!.AsArray())
        {
            var got = FormulaOps.Layout((string)c!["text"]!, (int)D414a(c["font_size"]), (int)D414a(c["w"]), (int)D414a(c["h"]),
                (int)D414a(c["page"]![0]), (int)D414a(c["page"]![1]));
            var a = c["answer"]!;
            string what = $"formula layout '{c["text"]}' {c["font_size"]} {c["w"]}x{c["h"]} on {c["page"]!.ToJsonString()}";
            Eq((string)a["kind"]!, got.Kind, what + " kind");
            Near414a(D414a(a["font_size"]), got.FontSize, what + " font size");
            if ((string)a["kind"]! == "fraction")
            {
                Eq($"{a["numerator"]}|{a["denominator"]}|{a["spacing"]}|{a["bar_thickness"]}|{a["bar_extra"]}",
                    $"{got.Numerator}|{got.Denominator}|{got.Spacing}|{got.BarThickness}|{got.BarExtra}", what);
                Near414a(D414a(a["bar_y"]), got.BarY, what + " bar y");
            }
            else
            {
                Near414a(D414a(a["x"]), got.X, what + " x");
                Near414a(D414a(a["y"]), got.Y, what + " y");
            }
            n++;
        }
        Measurements["t119_cases"] = n;

        // DocumentModel.Apply: one undo step; refused lists change nothing
        var page = new PageItem("pg", "image", "x.png");
        var m = new DocumentModel();
        m.Load([page], []);
        var s1 = new PageObject("s1", "pg", "ink", Brush: "pen", Points: [new ObjectPoint(0, 0), new ObjectPoint(1, 1)], InkGroupId: "g", InkStartedMs: 5, InkFinishedMs: 9);
        var s2 = s1 with { Id = "s2" };
        m.AddObjects([s1, s2]);
        True(m.Apply(["s1"], [s2 with { InkGroupId = "h" }], [new PageObject("f", "pg", "formula", Text: "1/2")]), "Apply changes");
        Eq("s2:h|f:formula", string.Join("|", m.Objects.Select(o => o.Id + ":" + (o.Kind == "ink" ? o.InkGroupId : o.Kind))), "Apply: removed, updated in place, added on top");
        m.Undo();
        Eq("s1:g:5:9|s2:g", string.Join("|", m.Objects.Select(o => o.Id + ":" + o.InkGroupId + (o.Id == "s1" ? $":{o.InkStartedMs}:{o.InkFinishedMs}" : ""))), "one undo step brings all back");
        foreach (var (name, act) in new (string, Action)[]
        {
            ("unknown remove", () => m.Apply(["nope"], [], [])),
            ("unknown update", () => m.Apply([], [s1 with { Id = "nope" }], [])),
            ("added id in use", () => m.Apply([], [], [s1])),
            ("same id twice", () => m.Apply(["s1"], [s1], [])),
            ("bad kind", () => m.Apply([], [], [new PageObject("z", "pg", "nonsense")])),
        })
        {
            bool refused = false;
            try { act(); } catch (CollectionException ex) when (ex.Code == "BAD_ARGUMENT") { refused = true; }
            True(refused, "Apply refuses: " + name);
            Eq("s1|s2", string.Join("|", m.Objects.Select(o => o.Id)), "nothing changed after: " + name);
        }
        True(!m.Apply([], [], []), "empty Apply is no step");
        True(PageObject.Kinds.Contains("formula"), "formula is a kind");
        var turned = PageTransform.Object(s1, 90, null);
        Eq("g|5|9", $"{turned.InkGroupId}|{turned.InkStartedMs}|{turned.InkFinishedMs}", "turning a page keeps the group fields");
    }
}
